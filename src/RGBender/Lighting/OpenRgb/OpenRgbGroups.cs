using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;

namespace RGBender;

internal sealed partial class OpenRgbClient
{
    internal static bool IsRazerPeripheral(RgbController device) =>
        device.Vendor.Equals("Razer", StringComparison.OrdinalIgnoreCase) && (device.Keyboard || device.Kind == 6);

    public async Task RunLinkedAsync(RazerProfile profile, IProgress<int> connected, CancellationToken token)
    {
        using var client = await ConnectAsync(token);
        NetworkStream stream = client.GetStream();
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(40));
        var clock = Stopwatch.StartNew();
        uint version = await HandshakeAsync(stream, token);
        RgbController[] previous = [];
        do
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(4));
            CancellationToken request = deadline.Token;
            var devices = (await ReadControllersAsync(stream, version, request)).Where(IsRazerPeripheral).ToArray();
            if (devices.Length == 0)
                throw new IOException("No Razer keyboard or mouse was detected. Plug in your device and refresh.");

            bool changed = devices.Length != previous.Length ||
                !devices.Zip(previous).All(pair => pair.First.Id == pair.Second.Id && pair.First.Matches(pair.Second));
            uint packed = Pack(profile.Frame(clock.Elapsed.TotalSeconds));
            using var updates = new MemoryStream();
            foreach (RgbController device in devices)
            {
                RgbMode direct = device.Modes.FirstOrDefault(mode => mode.HasLedColors && mode.Name == "Direct") ??
                    throw new IOException($"{device.Name} does not expose direct lighting.");
                if (device.LedColors.Length == 0)
                    throw new IOException($"{device.Name} has no lighting LEDs.");

                if (device.ActiveMode != direct.Index || (direct.HasBrightness && direct.Brightness != direct.BrightnessMax))
                    updates.Write(BuildPacket(device.Id, UpdateMode, EncodeMode(direct with { Brightness = direct.BrightnessMax }, version)));

                uint[] colors = Enumerable.Repeat(packed, device.LedColors.Length).ToArray();
                updates.Write(BuildPacket(device.Id, UpdateLeds, EncodeLeds(colors, null)));
            }
            await stream.WriteAsync(updates.GetBuffer().AsMemory(0, checked((int)updates.Length)), request);

            if (changed || !profile.IsAnimated)
            {
                foreach (RgbController device in devices)
                {
                    RgbController observed = await ReadControllerAsync(stream, device.Id, version, request);
                    if (!observed.Matches(device) || observed.LedColors.Length != device.LedColors.Length ||
                        observed.LedColors.Any(value => value != packed))
                        throw new IOException($"{device.Name} did not confirm the linked color.");
                }
                connected.Report(devices.Length);
            }

            previous = devices;
            if (!profile.IsAnimated)
                return;
        }
        while (await timer.WaitForNextTickAsync(token));
    }

    public async Task RunFanAnimationAsync(RgbController target, IReadOnlyList<FanOutput> profiles, CancellationToken token)
    {
        using var client = await ConnectAsync(token);
        NetworkStream stream = client.GetStream();
        uint version = await HandshakeAsync(stream, token);
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(40));
        var clock = Stopwatch.StartNew();
        uint? previousId = null;

        do
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(4));
            CancellationToken request = deadline.Token;
            var current = (await ReadControllersAsync(stream, version, request)).Where(device => device.Matches(target)).Take(2).ToArray();
            if (current.Length != 1)
                throw new IOException("The fan lighting controller disconnected.");

            RgbController device = current[0];
            RgbMode direct = device.Modes.FirstOrDefault(mode => mode.HasLedColors && mode.Name == "Direct") ??
                throw new IOException("The motherboard does not expose direct fan lighting.");
            if (device.ActiveMode != direct.Index)
                await SendAsync(stream, device.Id, UpdateMode, EncodeMode(direct, version), request);

            var frames = new List<(int Offset, uint[] Colors)>();
            double seconds = clock.Elapsed.TotalSeconds;
            foreach (FanOutput profile in profiles)
            {
                RgbZone? zone = device.Zones.FirstOrDefault(item => item.Name == profile.Header && item.LedCount == profile.LedCount);
                if (zone is null)
                    throw new IOException($"{profile.Name} is disconnected or its LED count changed.");

                uint[] colors = profile.Render(seconds);
                await SendAsync(stream, device.Id, UpdateZoneLeds, EncodeLeds(colors, zone.Index), request);
                if (previousId != device.Id)
                {
                    int offset = checked((int)device.Zones.Take(zone.Index).Sum(item => (long)item.LedCount));
                    frames.Add((offset, colors));
                }
            }

            if (previousId != device.Id)
            {
                RgbController observed = await ReadControllerAsync(stream, device.Id, version, request);
                if (!observed.Matches(device) || frames.Any(frame =>
                        !observed.LedColors.Skip(frame.Offset).Take(frame.Colors.Length).SequenceEqual(frame.Colors)))
                    throw new IOException("The fan controller did not confirm the effect.");
                previousId = device.Id;
            }
        }
        while (await timer.WaitForNextTickAsync(token));
    }

    public async Task BlackoutFansAsync(RgbController target, IReadOnlyList<FanOutput> mapped, CancellationToken token)
    {
        using var client = await ConnectAsync(token);
        NetworkStream stream = client.GetStream();
        uint version = await HandshakeAsync(stream, token);
        RgbController[] matches = (await ReadControllersAsync(stream, version, token))
            .Where(device => device.Matches(target)).Take(2).ToArray();
        if (matches.Length != 1)
            throw new IOException("The fan controller is unavailable.");

        RgbController device = matches[0];
        RgbZone[] zones = device.Zones.Where(zone => zone.LedCount > 0 &&
            mapped.Any(output => output.Header == zone.Name && output.LedCount == zone.LedCount)).ToArray();
        if (zones.Length == 0)
            return;

        RgbMode direct = device.Modes.FirstOrDefault(mode => mode.HasLedColors && mode.Name == "Direct") ??
            throw new IOException("The motherboard does not expose direct fan lighting.");
        if (device.ActiveMode != direct.Index)
            await SendAsync(stream, device.Id, UpdateMode, EncodeMode(direct, version), token);

        foreach (RgbZone zone in zones)
            await SendAsync(stream, device.Id, UpdateZoneLeds, EncodeLeds(new uint[checked((int)zone.LedCount)], zone.Index), token);

        RgbController observed = await ReadControllerAsync(stream, device.Id, version, token);
        if (!observed.Matches(device) || zones.Any(zone =>
        {
            int offset = checked((int)device.Zones.Take(zone.Index).Sum(item => (long)item.LedCount));
            return observed.LedColors.Length < offset + zone.LedCount ||
                observed.LedColors.Skip(offset).Take(checked((int)zone.LedCount)).Any(value => value != 0);
        }))
            throw new IOException("The fan controller did not confirm lights off.");
    }

    public async Task<RgbController> ConfigureZoneAsync(RgbController target, RgbZone selected, uint count, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        var request = deadline.Token;
        using var client = await ConnectAsync(request);
        NetworkStream stream = client.GetStream();
        uint version = await HandshakeAsync(stream, request);
        var matches = (await ReadControllersAsync(stream, version, request)).Where(item => item.Matches(target)).Take(2).ToArray();
        if (matches.Length != 1)
            throw new IOException("The fan lighting controller changed. Refresh the device list before configuring it.");

        RgbController controller = matches[0];
        RgbZone? zone = controller.Zones.FirstOrDefault(item => item.Index == selected.Index && item.Name == selected.Name);
        if (zone is null || count < zone.MinLeds || count > zone.MaxLeds || count > ushort.MaxValue)
            throw new IOException("The LED count is outside this header's supported range.");

        if (count == zone.LedCount)
            return controller;

        byte[] payload = new byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(payload, zone.Index);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(4), count);
        await SendAsync(stream, controller.Id, 1000, payload, request);
        RgbController confirmed = await ReadControllerAsync(stream, controller.Id, version, request);
        if (!confirmed.Matches(controller) || !confirmed.Zones.Any(item => item.Name == zone.Name && item.LedCount == count))
            throw new IOException("The lighting controller did not confirm that LED count.");
        return confirmed;
    }
}
