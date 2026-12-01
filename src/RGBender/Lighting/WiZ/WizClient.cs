using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;

namespace RGBender;

internal sealed class WizCommandException(string message, WizReading? reading = null) : IOException(message)
{
    public WizReading? Reading { get; } = reading;
}

internal sealed class WizClient
{
    private const int Port = 38899;
    private static readonly byte[] GetPilot = Encode("getPilot", new { });

    public async Task<IReadOnlyList<WizReading>> DiscoverAsync(CancellationToken cancellationToken)
    {
        using var client = new UdpClient(AddressFamily.InterNetwork) { EnableBroadcast = true };
        var found = new Dictionary<string, WizReading>(StringComparer.Ordinal);
        SocketException? sendFailure = null;
        bool sent = false;

        foreach (IPAddress address in BroadcastAddresses())
        {
            try
            {
                await client.SendAsync(GetPilot, new IPEndPoint(address, Port), cancellationToken);
                sent = true;
            }
            catch (SocketException ex)
            {
                sendFailure = ex;
            }
        }

        if (!sent && sendFailure is not null)
            throw sendFailure;

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromMilliseconds(1200));
        try
        {
            while (!deadline.IsCancellationRequested)
            {
                UdpReceiveResult packet = await client.ReceiveAsync(deadline.Token);
                if (packet.RemoteEndPoint.Port == Port && ParsePilot(packet) is { } reading)
                    found[reading.Id] = reading;
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // The discovery window expired after collecting available replies.
        }

        cancellationToken.ThrowIfCancellationRequested();
        return found.Values.ToList();
    }

    public async Task<WizReading?> ProbeAsync(IPAddress address, CancellationToken cancellationToken)
    {
        UdpReceiveResult? reply = await RequestAsync(address, GetPilot, "getPilot", cancellationToken);
        return reply is { } packet ? ParsePilot(packet) : null;
    }

    public async Task<WizReading> SetAsync(SavedLight light, object parameters,
        CancellationToken cancellationToken, bool quick = false)
    {
        var address = IPAddress.Parse(light.Address);
        if (await ProbeAsync(address, cancellationToken) is not { } before || before.Id != light.Id)
            throw new IOException("That light is offline or has a new IP address.");

        CommandReply reply = await SendCommandAsync(address, parameters, cancellationToken, quick ? 1 : 2);
        return reply switch
        {
            CommandReply.Accepted => before,
            CommandReply.Missing => throw new IOException("The light did not acknowledge the command."),
            _ => throw new IOException("The light rejected the command.")
        };
    }

    public async Task<WizReading> FindLightAsync(SavedLight light, CancellationToken token)
    {
        if (await ProbeAsync(IPAddress.Parse(light.Address), token) is { } current && current.Id == light.Id)
            return current;

        return (await DiscoverAsync(token)).FirstOrDefault(reading => reading.Id == light.Id) ??
            throw new WizCommandException("Bulb offline. Check its power and WiZ local communication, then retry.");
    }

    public async Task<WizReading> SetAndConfirmAsync(SavedLight light, object parameters,
        Func<WizReading, bool> matches, CancellationToken token)
    {
        WizReading before = await FindLightAsync(light, token);
        if (await SendCommandAsync(before.Address, parameters, token) == CommandReply.Rejected)
            throw new WizCommandException("The bulb rejected the change.", before);

        WizReading? last = null;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (await ProbeAsync(before.Address, token) is { } current && current.Id == light.Id)
            {
                if (matches(current))
                    return current;
                last = current;
            }
            if (attempt == 0)
                await Task.Delay(150, token);
        }

        throw last is null
            ? new WizCommandException("The bulb stopped replying before its state could be confirmed.")
            : new WizCommandException("The bulb replied, but did not report the requested change.", last);
    }

    private enum CommandReply { Missing, Accepted, Rejected }

    private static async Task<CommandReply> SendCommandAsync(IPAddress address, object parameters,
        CancellationToken token, int attempts = 2)
    {
        UdpReceiveResult? reply = await RequestAsync(address, Encode("setPilot", parameters), "setPilot", token, attempts);
        if (reply is null)
            return CommandReply.Missing;

        return ReadObject(reply.Value.Buffer) is { } response &&
            response.TryGetProperty("result", out JsonElement result) && result.ValueKind == JsonValueKind.Object &&
            result.TryGetProperty("success", out JsonElement success) && success.ValueKind == JsonValueKind.True
                ? CommandReply.Accepted : CommandReply.Rejected;
    }

    public async Task RestoreAppearanceAsync(SavedLight light, WizReading current, WizReading desired, CancellationToken token)
    {
        if (current == desired)
            return;
        if (current with { IsOn = desired.IsOn } != desired)
            await SetAsync(light, RestoreCommand(desired with { IsOn = true }), token);
        if (!desired.IsOn || current with { IsOn = desired.IsOn } == desired)
            await SetAsync(light, new { state = desired.IsOn }, token);
    }

    public static object SyncColorCommand(RgbColor color, int brightness)
    {
        // Keep the local dimming command in the supported range and use RGB levels for the last 1–9%.
        const int minimumDimming = 10;
        if (brightness < minimumDimming)
            color = EffectColors.Blend(default, color, (double)brightness / minimumDimming);
        return ColorCommand(color, Math.Max(minimumDimming, brightness));
    }

    public static object ScreenColorCommand(RgbColor sample, int brightness)
    {
        int peak = Math.Max(sample.Red, Math.Max(sample.Green, sample.Blue));
        RgbColor color = LightingSyncFrame.AtFullBrightness(sample);
        if (brightness < 10)
            color = EffectColors.Blend(default, color, brightness / 10.0);

        // Keep shadows on RGB. Blend in the stronger white emitter for bright neutral screen colors.
        double whiteMix = Math.Clamp((peak - 125) / 85.0, 0, 1);
        int white = (int)Math.Round(Math.Min(color.Red, Math.Min(color.Green, color.Blue)) * whiteMix);
        return new { state = true, r = color.Red - white, g = color.Green - white, b = color.Blue - white,
            c = white, w = 0, dimming = Math.Max(10, brightness) };
    }

    public static object ColorCommand(RgbColor color, int brightness) => new
    {
        state = true, r = color.Red, g = color.Green, b = color.Blue, c = 0, w = 0, dimming = brightness
    };

    public static object RestoreCommand(WizReading reading)
    {
        if (!reading.IsOn)
            return new { state = false };
        if (reading.Scene is > 0)
            return new { state = true, sceneId = reading.Scene.Value, dimming = reading.Brightness };
        if (reading.Color is { } color)
        {
            return new
            {
                state = true, r = color.Red, g = color.Green, b = color.Blue,
                c = reading.CoolWhite ?? 0, w = reading.WarmWhite ?? 0, dimming = reading.Brightness
            };
        }
        if (reading.Temperature is { } temperature)
            return new { state = true, temp = temperature, dimming = reading.Brightness };

        return new { state = true, dimming = reading.Brightness };
    }

    public static string? NormalizeId(string? id)
    {
        if (id is null)
            return null;

        string digits = id.Replace(":", "").Replace("-", "");
        return digits.Length == 12 && digits.All(Uri.IsHexDigit) ? digits.ToLowerInvariant() : null;
    }

    public static bool TryLocalAddress(string text, out IPAddress? address)
    {
        if (!IPAddress.TryParse(text.Trim(), out address) || address.AddressFamily != AddressFamily.InterNetwork)
            return false;

        byte[] bytes = address.GetAddressBytes();
        return IPAddress.IsLoopback(address) || bytes[0] == 10 ||
            (bytes[0] == 172 && bytes[1] is >= 16 and <= 31) ||
            (bytes[0] == 192 && bytes[1] == 168) ||
            (bytes[0] == 169 && bytes[1] == 254);
    }

    private static IEnumerable<IPAddress> BroadcastAddresses()
    {
        var addresses = new HashSet<IPAddress> { IPAddress.Broadcast };
        foreach (NetworkInterface adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (adapter.OperationalStatus != OperationalStatus.Up ||
                adapter.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                continue;

            foreach (UnicastIPAddressInformation local in adapter.GetIPProperties().UnicastAddresses)
            {
                if (local.Address.AddressFamily != AddressFamily.InterNetwork || local.PrefixLength >= 31)
                    continue;

                byte[] address = local.Address.GetAddressBytes();
                byte[] mask = local.IPv4Mask.GetAddressBytes();
                for (int i = 0; i < address.Length; i++)
                    address[i] = (byte)(address[i] | ~mask[i]);
                addresses.Add(new IPAddress(address));
            }
        }

        return addresses;
    }

    private static async Task<UdpReceiveResult?> RequestAsync(IPAddress address, byte[] payload,
        string method, CancellationToken cancellationToken, int attempts = 2)
    {
        using var client = new UdpClient(AddressFamily.InterNetwork);
        client.Connect(address, Port);

        for (int attempt = 0; attempt < attempts; attempt++)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(TimeSpan.FromMilliseconds(400));
            try
            {
                await client.SendAsync(payload.AsMemory(), deadline.Token);
                while (!deadline.IsCancellationRequested)
                {
                    UdpReceiveResult packet = await client.ReceiveAsync(deadline.Token);
                    if (ReadObject(packet.Buffer) is { } response && Text(response, "method") == method)
                        return packet;
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // A single UDP request can be lost. Retry within the caller's cancellation window.
            }
            catch (SocketException ex) when (ex.SocketErrorCode is SocketError.ConnectionReset or SocketError.ConnectionRefused)
            {
                // Windows can report an ICMP port rejection through a connected UDP socket.
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        return null;
    }

    private static WizReading? ParsePilot(UdpReceiveResult packet)
    {
        if (ReadObject(packet.Buffer) is not { } response || Text(response, "method") != "getPilot" ||
            !response.TryGetProperty("result", out JsonElement result) ||
            result.ValueKind != JsonValueKind.Object || NormalizeId(Text(result, "mac")) is not { } id ||
            !result.TryGetProperty("state", out JsonElement power) ||
            power.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
            Integer(result, "dimming") is not { } brightness)
        {
            return null;
        }

        var color = Channel(result, "r") is { } r && Channel(result, "g") is { } g && Channel(result, "b") is { } b
            ? new RgbColor(r, g, b) : (RgbColor?)null;

        return new WizReading(id, packet.RemoteEndPoint.Address, power.GetBoolean(), Math.Clamp(brightness, 10, 100),
            color, Integer(result, "temp"), Integer(result, "sceneId"), Channel(result, "c"), Channel(result, "w"));
    }

    private static byte[] Encode(string method, object parameters) =>
        JsonSerializer.SerializeToUtf8Bytes(new { method, @params = parameters });

    private static JsonElement? ReadObject(byte[] payload)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(payload);
            return document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.Clone() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Text(JsonElement obj, string key) =>
        obj.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int? Integer(JsonElement obj, string key) =>
        obj.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt32(out int number) ? number : null;

    private static byte? Channel(JsonElement obj, string key) =>
        Integer(obj, key) is int value and >= 0 and <= 255 ? (byte)value : null;
}
