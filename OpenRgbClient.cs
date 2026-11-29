using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace RGBender;

internal sealed record RgbZone(int Index, string Name, uint LedCount, uint MinLeds, uint MaxLeds)
{
    public string Label => LedCount == 0 ? $"{Name} · No LEDs configured" : $"{Name} · {LedCount} {(LedCount == 1 ? "LED" : "LEDs")}";
    public override string ToString() => Label;
}

internal sealed record RgbMode(int Index, string Name, int NativeValue, uint Flags, uint SpeedMin, uint SpeedMax,
    uint BrightnessMin, uint BrightnessMax, uint ColorsMin, uint ColorsMax, uint Speed, uint Brightness,
    uint Direction, uint ColorMode, uint[] Colors)
{
    public bool HasSpeed => (Flags & 1) != 0 && SpeedMax > SpeedMin;
    public bool HasBrightness => (Flags & 16) != 0 && BrightnessMax > BrightnessMin;
    public bool HasModeColors => (Flags & 64) != 0;
    public bool HasLedColors => ColorMode == 1 && (Flags & 32) != 0;
    public bool AcceptsColor => HasModeColors || HasLedColors;
    public override string ToString() => Name;
}

internal sealed record RgbController(uint Id, int Kind, string Name, string Vendor, string Serial, string Location,
    int ActiveMode, IReadOnlyList<RgbMode> Modes, IReadOnlyList<RgbZone> Zones, uint[] LedColors)
{
    public bool Keyboard => Kind is 5 or 18;
    public override string ToString() => Name;
    public string Details => $"{Vendor} · {Zones.Count} {(Zones.Count == 1 ? "zone" : "zones")} · OpenRGB";
    public bool Matches(RgbController other) => Kind == other.Kind && Name == other.Name && Vendor == other.Vendor &&
        Serial == other.Serial && Location == other.Location;
}

internal sealed partial class OpenRgbClient(int port = 6742)
{
    private const uint Protocol = 5;
    private const uint CountPacket = 0, DataPacket = 1, VersionPacket = 40, NamePacket = 50;
    private const uint UpdateLeds = 1050, UpdateZoneLeds = 1051, UpdateMode = 1101;

    public static uint Pack(RgbColor color) => color.Red | ((uint)color.Green << 8) | ((uint)color.Blue << 16);
    public static RgbColor Unpack(uint color) => new((byte)color, (byte)(color >> 8), (byte)(color >> 16));

    public async Task<IReadOnlyList<RgbController>> DiscoverAsync(CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        using var client = await ConnectAsync(deadline.Token);
        uint version = await HandshakeAsync(client.GetStream(), deadline.Token);
        return await ReadControllersAsync(client.GetStream(), version, deadline.Token);
    }

    public async Task<RgbController> ApplyAsync(RgbController target, RgbMode selection, RgbZone? selectedZone,
        RgbColor? color, uint speed, uint brightness, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(6));
        CancellationToken token = deadline.Token;
        using var client = await ConnectAsync(token);
        NetworkStream stream = client.GetStream();
        uint version = await HandshakeAsync(stream, token);
        IReadOnlyList<RgbController> devices = await ReadControllersAsync(stream, version, token);
        RgbController[] matches = devices.Where(device => device.Matches(target)).Take(2).ToArray();
        if (matches.Length != 1)
            throw new IOException("The lighting device changed. Refresh the device list before applying an effect.");

        RgbController controller = matches[0];
        RgbMode? mode = controller.Modes.FirstOrDefault(candidate => candidate.Index == selection.Index && candidate.Name == selection.Name);
        if (mode is null)
            throw new IOException("This lighting effect is no longer available. Refresh the device list.");

        RgbZone? zone = null;
        if (selectedZone is not null)
        {
            zone = controller.Zones.FirstOrDefault(candidate => candidate.Index == selectedZone.Index &&
                candidate.Name == selectedZone.Name && candidate.LedCount == selectedZone.LedCount);
            if (!mode.HasLedColors || zone is null || zone.LedCount == 0)
                throw new IOException("This effect cannot target the selected zone.");
        }

        int ledCount = zone is null ? controller.LedColors.Length : checked((int)zone.LedCount);
        if (color is not null && mode.HasLedColors && ledCount is <= 0 or > ushort.MaxValue)
            throw new IOException("No usable LEDs are configured for this selection.");

        uint[] modeColors = mode.Colors;
        if (color is { } chosenColor && mode.HasModeColors)
        {
            if (mode.ColorsMax < mode.ColorsMin || mode.ColorsMax == 0)
                throw new IOException("The device did not report a valid effect color range.");
            uint count = Math.Clamp(Math.Max((uint)mode.Colors.Length, 1), mode.ColorsMin, mode.ColorsMax);
            if (count is 0 or > 1024)
                throw new IOException("The device reported an unsupported effect color count.");
            modeColors = Enumerable.Repeat(Pack(chosenColor), (int)count).ToArray();
        }

        var updated = mode with
        {
            Speed = mode.HasSpeed ? Math.Clamp(speed, mode.SpeedMin, mode.SpeedMax) : mode.Speed,
            Brightness = mode.HasBrightness ? Math.Clamp(brightness, mode.BrightnessMin, mode.BrightnessMax) : mode.Brightness,
            ColorMode = color is not null && mode.HasModeColors ? 2u : mode.ColorMode,
            Colors = modeColors
        };

        if (controller.ActiveMode != mode.Index || updated.Speed != mode.Speed || updated.Brightness != mode.Brightness ||
            updated.ColorMode != mode.ColorMode || !updated.Colors.SequenceEqual(mode.Colors))
            await SendAsync(stream, controller.Id, UpdateMode, EncodeMode(updated, version), token);

        uint[]? colors = null;
        if (mode.HasLedColors && color is { } ledColor)
        {
            colors = Enumerable.Repeat(Pack(ledColor), ledCount).ToArray();
            await SendAsync(stream, controller.Id, zone is null ? UpdateLeds : UpdateZoneLeds,
                EncodeLeds(colors, zone?.Index), token);
        }

        RgbController observed = await ReadControllerAsync(stream, controller.Id, version, token);
        if (!observed.Matches(controller) || observed.ActiveMode != mode.Index)
            throw new IOException("OpenRGB did not confirm the selected effect. Close any other app driving this device and try again.");

        RgbMode confirmed = observed.Modes.FirstOrDefault(candidate => candidate.Index == observed.ActiveMode) ??
            throw new IOException("OpenRGB did not report details for the active effect.");
        if ((mode.HasSpeed && confirmed.Speed != updated.Speed) || (mode.HasBrightness && confirmed.Brightness != updated.Brightness) ||
            (mode.HasModeColors && color is not null && !confirmed.Colors.SequenceEqual(updated.Colors)))
            throw new IOException("OpenRGB reported different effect settings after the update.");

        if (colors is not null)
        {
            int offset = zone is null ? 0 : checked((int)controller.Zones.Take(zone.Index).Sum(item => (long)item.LedCount));
            if (!observed.LedColors.Skip(offset).Take(colors.Length).SequenceEqual(colors))
                throw new IOException("OpenRGB did not confirm the requested LED color.");
        }

        return observed;
    }

    private async Task<TcpClient> ConnectAsync(CancellationToken token)
    {
        var client = new TcpClient();
        try
        {
            await client.ConnectAsync(IPAddress.Loopback, port, token);
            client.NoDelay = true;
            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private static async Task<uint> HandshakeAsync(NetworkStream stream, CancellationToken token)
    {
        await SendAsync(stream, 0, VersionPacket, UIntBytes(Protocol), token);
        byte[] reply = await ReceiveAsync(stream, VersionPacket, 0, token);
        if (reply.Length != 4)
            throw new IOException("OpenRGB sent an invalid protocol response.");
        uint version = Math.Min(Protocol, BinaryPrimitives.ReadUInt32LittleEndian(reply));
        if (version < 3)
            throw new IOException("Update OpenRGB to enable lighting controls.");
        await SendAsync(stream, 0, NamePacket, Encoding.UTF8.GetBytes("RGBender\0"), token);
        return version;
    }

    private static async Task<IReadOnlyList<RgbController>> ReadControllersAsync(NetworkStream stream, uint version, CancellationToken token)
    {
        await SendAsync(stream, 0, CountPacket, [], token);
        byte[] reply = await ReceiveAsync(stream, CountPacket, 0, token);
        if (reply.Length != 4)
            throw new IOException("OpenRGB sent an invalid device count.");
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(reply);
        if (count > 128)
            throw new IOException("OpenRGB reported too many devices.");

        var devices = new List<RgbController>();
        for (uint id = 0; id < count; id++)
            devices.Add(await ReadControllerAsync(stream, id, version, token));
        return devices;
    }

    private static async Task<RgbController> ReadControllerAsync(NetworkStream stream, uint id, uint version, CancellationToken token)
    {
        await SendAsync(stream, id, DataPacket, UIntBytes(version), token);
        return DecodeController(id, await ReceiveAsync(stream, DataPacket, id, token), version);
    }

    private static RgbController DecodeController(uint id, byte[] payload, uint version)
    {
        using var reader = new BinaryReader(new MemoryStream(payload, writable: false));
        if (reader.ReadUInt32() != payload.Length)
            throw new IOException("OpenRGB returned an incomplete device description.");
        int kind = reader.ReadInt32();
        string name = ReadString(reader);
        string vendor = ReadString(reader);
        _ = ReadString(reader); // Description
        _ = ReadString(reader); // Device version
        string serial = ReadString(reader);
        string location = ReadString(reader);
        int modeCount = reader.ReadUInt16();
        int active = reader.ReadInt32();
        var modes = new List<RgbMode>(modeCount);
        for (int i = 0; i < modeCount; i++)
        {
            modes.Add(new RgbMode(i, ReadString(reader), reader.ReadInt32(), reader.ReadUInt32(), reader.ReadUInt32(),
                reader.ReadUInt32(), reader.ReadUInt32(), reader.ReadUInt32(), reader.ReadUInt32(), reader.ReadUInt32(),
                reader.ReadUInt32(), reader.ReadUInt32(), reader.ReadUInt32(), reader.ReadUInt32(), ReadColors(reader)));
        }

        int zoneCount = reader.ReadUInt16();
        var zones = new List<RgbZone>(zoneCount);
        for (int i = 0; i < zoneCount; i++)
        {
            string zoneName = ReadString(reader);
            Skip(reader, 4); // Zone type
            uint minimum = reader.ReadUInt32();
            uint maximum = reader.ReadUInt32();
            uint ledCount = reader.ReadUInt32();
            Skip(reader, reader.ReadUInt16()); // Optional matrix map
            if (version >= 4)
            {
                int segmentCount = reader.ReadUInt16();
                for (int segment = 0; segment < segmentCount; segment++)
                {
                    _ = ReadString(reader);
                    Skip(reader, 12);
                }
            }
            if (version >= 5)
                Skip(reader, 4); // Zone flags
            zones.Add(new RgbZone(i, zoneName, ledCount, minimum, maximum));
        }

        int leds = reader.ReadUInt16();
        for (int i = 0; i < leds; i++)
        {
            _ = ReadString(reader);
            Skip(reader, 4);
        }

        return new RgbController(id, kind, name, vendor, serial, location, active, modes, zones, ReadColors(reader));
    }

    private static string ReadString(BinaryReader reader)
    {
        int size = reader.ReadUInt16();
        byte[] bytes = reader.ReadBytes(size);
        if (bytes.Length != size)
            throw new EndOfStreamException("OpenRGB sent an incomplete string.");
        return Encoding.UTF8.GetString(bytes).TrimEnd('\0');
    }

    private static void Skip(BinaryReader reader, int size)
    {
        Stream stream = reader.BaseStream;
        if (size > stream.Length - stream.Position)
            throw new EndOfStreamException("OpenRGB sent an incomplete device description.");
        stream.Position += size;
    }

    private static uint[] ReadColors(BinaryReader reader)
    {
        var values = new uint[reader.ReadUInt16()];
        for (int i = 0; i < values.Length; i++)
            values[i] = reader.ReadUInt32();
        return values;
    }

    private static void WriteColors(BinaryWriter writer, uint[] colors)
    {
        writer.Write(checked((ushort)colors.Length));
        foreach (uint color in colors)
            writer.Write(color);
    }

    private static byte[] EncodeMode(RgbMode mode, uint version)
    {
        using var data = new MemoryStream();
        using var writer = new BinaryWriter(data);
        writer.Write(0);
        writer.Write(mode.Index);
        byte[] name = Encoding.UTF8.GetBytes(mode.Name + "\0");
        writer.Write(checked((ushort)name.Length));
        writer.Write(name);
        writer.Write(mode.NativeValue);
        writer.Write(mode.Flags);
        writer.Write(mode.SpeedMin);
        writer.Write(mode.SpeedMax);
        if (version >= 3)
        {
            writer.Write(mode.BrightnessMin);
            writer.Write(mode.BrightnessMax);
        }
        writer.Write(mode.ColorsMin);
        writer.Write(mode.ColorsMax);
        writer.Write(mode.Speed);
        if (version >= 3)
            writer.Write(mode.Brightness);
        writer.Write(mode.Direction);
        writer.Write(mode.ColorMode);
        WriteColors(writer, mode.Colors);
        writer.Flush();
        byte[] message = data.ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(message, message.Length);
        return message;
    }

    private static byte[] EncodeLeds(uint[] colors, int? zone)
    {
        using var data = new MemoryStream();
        using var writer = new BinaryWriter(data);
        writer.Write(6 + 4 * colors.Length + (zone.HasValue ? 4 : 0));
        if (zone is int index)
            writer.Write(index);
        WriteColors(writer, colors);
        writer.Flush();
        return data.ToArray();
    }

    private static byte[] UIntBytes(uint value)
    {
        var buffer = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(buffer, value);
        return buffer;
    }

    private static ValueTask SendAsync(NetworkStream stream, uint device, uint code, byte[] data, CancellationToken token)
        => stream.WriteAsync(BuildPacket(device, code, data), token);

    private static byte[] BuildPacket(uint device, uint code, byte[] data)
    {
        var message = new byte[16 + data.Length];
        "ORGB"u8.CopyTo(message);
        BinaryPrimitives.WriteUInt32LittleEndian(message.AsSpan(4), device);
        BinaryPrimitives.WriteUInt32LittleEndian(message.AsSpan(8), code);
        BinaryPrimitives.WriteInt32LittleEndian(message.AsSpan(12), data.Length);
        data.CopyTo(message, 16);
        return message;
    }

    private static async Task<byte[]> ReceiveAsync(NetworkStream stream, uint expectedCode, uint device, CancellationToken token)
    {
        var header = new byte[16];
        for (int attempt = 0; attempt < 32; attempt++)
        {
            await stream.ReadExactlyAsync(header, token);
            if (!header.AsSpan(0, 4).SequenceEqual("ORGB"u8))
                throw new IOException("Invalid OpenRGB response.");
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(12));
            if (length > 2 * 1024 * 1024)
                throw new IOException("OpenRGB returned an oversized message.");
            var body = new byte[length];
            await stream.ReadExactlyAsync(body, token);
            if (BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4)) == device &&
                BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8)) == expectedCode)
                return body;
        }
        throw new IOException("OpenRGB did not return the expected response.");
    }
}
