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

    public Task<RgbController> ApplyFanFramesAsync(RgbController target, IReadOnlyList<FanOutput> profiles,
        Func<FanOutput, uint[]> render, CancellationToken token) =>
        WriteFanFramesAsync(target, profiles, (profile, _) => render(profile), continuous: false, null, token);

    public async Task RunFanAnimationAsync(RgbController target, IReadOnlyList<FanOutput> profiles,
        Func<FanOutput, double, uint[]> render, TaskCompletionSource? firstFrame, CancellationToken token) =>
        await WriteFanFramesAsync(target, profiles, render, continuous: true, firstFrame, token);

    private async Task<RgbController> WriteFanFramesAsync(RgbController target, IReadOnlyList<FanOutput> profiles,
        Func<FanOutput, double, uint[]> render, bool continuous, TaskCompletionSource? firstFrame, CancellationToken token)
    {
        using var client = await ConnectAsync(token);
        NetworkStream stream = client.GetStream();
        uint version = await HandshakeAsync(stream, token);
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(40));
        var clock = Stopwatch.StartNew();
        uint? previousId = null;
        var sent = new Dictionary<int, uint[]>();
        RgbController device;

        do
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(4));
            CancellationToken request = deadline.Token;
            var current = (await ReadControllersAsync(stream, version, request)).Where(item => item.Matches(target)).Take(2).ToArray();
            if (current.Length != 1)
                throw new IOException("The fan lighting controller disconnected.");

            device = current[0];
            RgbMode direct = device.Modes.FirstOrDefault(mode => mode.HasLedColors && mode.Name == "Direct") ??
                throw new IOException("The motherboard does not expose direct fan lighting.");
            bool modeChanged = device.ActiveMode != direct.Index || (direct.HasBrightness && direct.Brightness != direct.BrightnessMax);
            bool confirm = previousId != device.Id || modeChanged;
            if (modeChanged)
            {
                RgbMode full = direct.HasBrightness ? direct with { Brightness = direct.BrightnessMax } : direct;
                await SendAsync(stream, device.Id, UpdateMode, EncodeMode(full, version), request);
            }
            if (confirm)
                sent.Clear();

            double seconds = clock.Elapsed.TotalSeconds;
            foreach (FanOutput profile in profiles)
            {
                RgbZone? zone = device.Zones.FirstOrDefault(item => item.Name == profile.Header && item.LedCount == profile.LedCount);
                if (zone is null || zone.LedCount == 0)
                    throw new IOException($"{profile.Name} is disconnected or its LED count changed.");

                uint[] colors = render(profile, seconds);
                if (colors.Length != zone.LedCount)
                    throw new IOException($"RGBender rendered the wrong LED count for {profile.Name}.");
                int offset = LedOffset(device, zone.Index);
                if (device.LedColors.Length - offset < colors.Length)
                    throw new IOException($"The controller did not report all LED colors for {profile.Name}.");
                if (sent.TryGetValue(zone.Index, out uint[]? previous) && previous.AsSpan().SequenceEqual(colors) &&
                    device.LedColors.AsSpan().Slice(offset, colors.Length).SequenceEqual(colors))
                    continue;

                await SendAsync(stream, device.Id, UpdateZoneLeds, EncodeLeds(colors, zone.Index), request);
                sent[zone.Index] = colors;
            }

            if (confirm)
            {
                RgbController observed = await ReadControllerAsync(stream, device.Id, version, request);
                if (!observed.Matches(device) || observed.ActiveMode != direct.Index ||
                    (direct.HasBrightness && observed.Modes.FirstOrDefault(mode => mode.Index == direct.Index)?.Brightness != direct.BrightnessMax) ||
                    sent.Any(frame => !observed.LedColors.Skip(LedOffset(device, frame.Key)).Take(frame.Value.Length).SequenceEqual(frame.Value)))
                    throw new IOException("The fan controller did not confirm the requested LED frame.");
                device = observed;
                previousId = device.Id;
                firstFrame?.TrySetResult();
            }

            if (!continuous)
                return device;
        }
        while (await timer.WaitForNextTickAsync(token));

        return device;
    }

    internal static int LedOffset(RgbController device, int zoneIndex) =>
        checked((int)device.Zones.Take(zoneIndex).Sum(zone => (long)zone.LedCount));

    public async Task BlackoutFansAsync(RgbController target, IReadOnlyList<FanOutput> mapped, CancellationToken token) =>
        await ApplyFanFramesAsync(target, mapped, output => new uint[checked((int)output.LedCount)], token);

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
