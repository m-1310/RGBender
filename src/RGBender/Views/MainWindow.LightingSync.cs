using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;

namespace RGBender;

public partial class MainWindow
{
    private enum LightingActivity { Screen, Music, Blackout, SideTest }

    private async void SyncClicked(object sender, RoutedEventArgs e) => await RunLightingAsync(LightingActivity.Screen);
    private async void MusicClicked(object sender, RoutedEventArgs e) => await RunLightingAsync(LightingActivity.Music);
    private async void BlackoutClicked(object sender, RoutedEventArgs e) => await RunLightingAsync(LightingActivity.Blackout);
    private async void TestClicked(object sender, RoutedEventArgs e) => await RunLightingAsync(LightingActivity.SideTest);

    internal void ShowSharedLighting()
    {
        MainTabs.SelectedIndex = 0;
        Dispatcher.BeginInvoke(() => SharedLightingPanel.BringIntoView(), DispatcherPriority.Loaded);
    }

    private void ResumeScreenSyncIfReady()
    {
        bool assigned = AssignedLight(ScreenZone.Left)?.Reading is not null || AssignedLight(ScreenZone.Right)?.Reading is not null;
        if (!pendingScreenSync || closing || busy || lightingTask is not null || PcLighting.IsUpdating ||
            (!assigned && !PcLighting.HasMappedOutputs))
            return;

        pendingScreenSync = false;
        _ = RunLightingAsync(LightingActivity.Screen);
    }

    private async Task RunLightingAsync(LightingActivity mode)
    {
        if (closing || busy || (lightingTask is null && PcLighting.IsUpdating))
            return;

        string operation = ActivityName(mode);
        if (lightingTask is { } running)
        {
            if (lightingCancellation?.IsCancellationRequested != false)
                return;

            bool stopping = mode == lightingActivity;
            if (stopping && mode == LightingActivity.Screen && !RememberScreenSync(false))
                return;

            if (!stopping)
                busy = true;
            lightingCancellation.Cancel();
            SetStatus($"Stopping {ActivityName(lightingActivity).ToLowerInvariant()}…");
            UpdateControls();
            if (stopping)
                return;

            try { await running; }
            catch (Exception ex) when (IsLightingFailure(ex) || ex is OperationCanceledException) { }
            finally
            {
                await Dispatcher.Yield(DispatcherPriority.Background);
                busy = false;
                UpdateControls();
            }
            if (closing)
                return;
        }

        LightEntry[] targets = mode is LightingActivity.Screen or LightingActivity.SideTest
            ? new[] { AssignedLight(ScreenZone.Left), AssignedLight(ScreenZone.Right) }.OfType<LightEntry>().ToArray()
            : lights.ToArray();
        if (mode == LightingActivity.SideTest ? targets.Length != 2 : targets.Length == 0 && !PcLighting.HasMappedOutputs)
            return;
        if (mode != LightingActivity.SideTest && !RememberScreenSync(mode == LightingActivity.Screen))
            return;

        refreshCancellation?.Cancel();
        using var cancellation = new CancellationTokenSource();
        lightingActivity = mode;
        lightingCancellation = cancellation;
        lightingTask = mode == LightingActivity.SideTest
            ? RunSideTestAsync(targets, cancellation.Token)
            : RunSharedLightingAsync(mode, targets, cancellation.Token);
        SetStatus($"Starting {operation.ToLowerInvariant()}…");
        UpdateControls();

        string result;
        try
        {
            await lightingTask;
            result = mode == LightingActivity.SideTest ? "Both bulbs confirmed the test colors." : $"{operation} stopped.";
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            result = mode == LightingActivity.Blackout ? "Blackout ended. Previous lighting restored." : $"{operation} stopped.";
        }
        catch (Exception ex) when (IsLightingFailure(ex) || ex is OperationCanceledException)
        {
            result = ex is OperationCanceledException ? $"{operation} timed out." : $"{operation} stopped. {ex.Message}";
        }
        finally
        {
            lightingTask = null;
            lightingCancellation = null;
        }

        SetStatus(result);
        UpdateControls();
        if (!closing)
            SaveSyncPreferences();
    }

    private bool RememberScreenSync(bool resume)
    {
        pendingScreenSync = false;
        try
        {
            store.SaveScreenSync(resume);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            SetStatus($"Could not save the sync setting. {ex.Message}");
            return false;
        }
    }

    private static string ActivityName(LightingActivity mode) => mode switch
    {
        LightingActivity.Screen => "Screen sync",
        LightingActivity.Music => "Music sync",
        LightingActivity.Blackout => "Blackout",
        _ => "Side test"
    };

    private static bool IsLightingFailure(Exception ex) =>
        ex is Win32Exception or InvalidOperationException or IOException or SocketException or COMException or UnauthorizedAccessException;

    private async Task RunSharedLightingAsync(LightingActivity mode, LightEntry[] targets, CancellationToken token)
    {
        await Task.Yield();
        using var session = CancellationTokenSource.CreateLinkedTokenSource(token);
        CancellationToken request = session.Token;
        var originals = await ReadStatesAsync(targets, request);
        bool fansMapped = PcLighting.HasMappedOutputs;
        bool blackout = mode == LightingActivity.Blackout;
        if (originals.Count == 0 && !fansMapped)
            throw new IOException("No selected lights could be reached.");

        await using MusicCapture? music = mode == LightingActivity.Music ? new MusicCapture() : null;
        if (music is not null)
            await music.StartAsync(request);
        var changed = new HashSet<LightEntry>();
        screenSyncOriginals = originals;
        LightingSyncFrame shared = music?.ReadFrame() ?? LightingSyncFrame.Solid(new RgbColor(189, 168, 255));
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string? fanBlackoutFailure = null;

        Task fanTask = fansMapped ? DriveFansAsync() : HoldWithNoFansAsync();
        Task bulbTask = blackout ? BlackoutBulbsAsync() : StreamFramesAsync();
        try
        {
            await await Task.WhenAny(fanTask, bulbTask);
        }
        finally
        {
            session.Cancel();
            try { await Task.WhenAll(fanTask, bulbTask); }
            catch (OperationCanceledException) when (session.IsCancellationRequested) { }
            finally
            {
                try { await RestoreLightsAsync(originals, changed, powerOnly: blackout); }
                finally { screenSyncOriginals = null; }
            }
        }

        async Task DriveFansAsync()
        {
            try { await PcLighting.RunSharedAsync(() => Volatile.Read(ref shared), blackout, ready, request); }
            catch (Exception ex) when (blackout && (IsLightingFailure(ex) || ex is OperationCanceledException) &&
                !request.IsCancellationRequested)
            {
                fanBlackoutFailure = ex is OperationCanceledException ? "Fan lighting timed out." : ex.Message;
                ready.TrySetResult();
                await Task.Delay(Timeout.Infinite, request);
            }
        }

        Task HoldWithNoFansAsync()
        {
            ready.TrySetResult();
            return Task.Delay(Timeout.Infinite, request);
        }

        async Task BlackoutBulbsAsync()
        {
            var failures = targets.Where(light => !originals.ContainsKey(light)).Select(light => light.Name).ToList();
            string?[] unconfirmed = await Task.WhenAll(originals.Where(pair => pair.Value.IsOn).Select(async pair =>
            {
                LightEntry light = pair.Key;
                changed.Add(light);
                try
                {
                    var off = await wiz.SetAndConfirmAsync(light.Settings, new { state = false }, reading => !reading.IsOn, request);
                    light.Update(off);
                    return null;
                }
                catch (Exception ex) when (IsLightingFailure(ex))
                {
                    return light.Name;
                }
            }));
            failures.AddRange(unconfirmed.OfType<string>());
            await ready.Task.WaitAsync(request);
            if (originals.Count == 0 && fanBlackoutFailure is not null)
                throw new IOException($"No lighting could be confirmed off. {fanBlackoutFailure}");

            string bulbs = failures.Count == 0 ? "" : $" Could not confirm off for {string.Join(", ", failures)}.";
            string fans = fanBlackoutFailure is null ? "" : $" Fans: {fanBlackoutFailure}";
            SetStatus($"Blackout active.{bulbs}{fans}");
            UpdateControls();
            await Task.Delay(Timeout.Infinite, request);
        }

        async Task StreamFramesAsync()
        {
            var leftFilter = new ScreenColorFilter();
            var rightFilter = new ScreenColorFilter();
            var clock = Stopwatch.StartNew();
            var sent = new Dictionary<LightEntry, (RgbColor Color, int Brightness)>();
            double previousSample = 0;
            string source = music is null ? "the primary display" : "music playing on this PC";
            string connected = $"{originals.Count} WiZ {(originals.Count == 1 ? "bulb" : "bulbs")}";
            string brightnessMode = music is null ? "100% brightness" : "beat-reactive brightness";
            SetStatus($"Following {source} with {brightnessMode} on {connected}{(fansMapped ? " and mapped fans" : "")}.");
            LeftSwatch.Background = BrushFor(shared.Preview(shared.Left));
            RightSwatch.Background = BrushFor(shared.Preview(shared.Right));
            if (music is not null)
                SyncBrightnessHint.Text = $"Music brightness {shared.Brightness}%";
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(music is null ? 160 : 100));
            do
            {
                request.ThrowIfCancellationRequested();
                LightingSyncFrame frame;
                if (music is not null)
                {
                    frame = music.ReadFrame();
                }
                else
                {
                    SyncSettings settings = CurrentSyncSettings();
                    var sample = await Task.Run(() => DesktopColorSampler.Capture(settings.EdgeWidth), request);
                    double elapsed = clock.Elapsed.TotalSeconds;
                    double retention = Math.Pow(settings.Smoothing / 100.0, Math.Max(0.001, elapsed - previousSample) / 0.3);
                    previousSample = elapsed;
                    // A dark sample can mean the desktop is locked or the video is protected.
                    frame = new LightingSyncFrame(
                        ScreenColor(sample.Left, leftFilter, retention, shared.Left),
                        ScreenColor(sample.Right, rightFilter, retention, shared.Right));
                }

                LightingSyncFrame previous = shared;
                if (frame != previous)
                {
                    Volatile.Write(ref shared, frame);
                    if (frame.Left != previous.Left || frame.Brightness != previous.Brightness)
                        LeftSwatch.Background = BrushFor(frame.Preview(frame.Left));
                    if (frame.Right != previous.Right || frame.Brightness != previous.Brightness)
                        RightSwatch.Background = BrushFor(frame.Preview(frame.Right));
                    if (music is not null && frame.Brightness != previous.Brightness)
                        SyncBrightnessHint.Text = $"Music brightness {frame.Brightness}%";
                }
                await Task.WhenAll(originals.Keys.Select(async light =>
                {
                    RgbColor color = light.Zone == ScreenZone.Right ? frame.Right : frame.Left;
                    int brightness = frame.Brightness;
                    bool hasLast = sent.TryGetValue(light, out var last);
                    if (hasLast && last.Brightness == brightness && (brightness == 0 || ColorDistance(last.Color, color) < 4))
                        return;

                    bool isOn = brightness > 0;
                    bool wasOn = hasLast ? last.Brightness > 0 : originals[light].IsOn;
                    if (isOn || wasOn)
                    {
                        changed.Add(light);
                        var command = isOn ? WizClient.SyncColorCommand(color, brightness) : new { state = false };
                        WizReading before = await wiz.SetAsync(light.Settings, command, request, quick: true);
                        if (light.Reading?.IsOn != isOn)
                        {
                            light.Update(isOn ? before with { IsOn = true, Color = color, Brightness = Math.Max(10, brightness), Scene = 0 }
                                : before with { IsOn = false });
                            UpdateControls();
                        }
                    }
                    sent[light] = (color, brightness);
                }));
            }
            while (await timer.WaitForNextTickAsync(request));
        }
    }

    private static RgbColor ScreenColor(RgbColor sample, ScreenColorFilter filter, double retention, RgbColor previous) =>
        Math.Max(sample.Red, Math.Max(sample.Green, sample.Blue)) < 4 ? previous :
        LightingSyncFrame.AtFullBrightness(filter.Add(sample, retention));

    private Task BlackoutWiZForShutdownAsync()
    {
        SavedLight[] targets = lights.Select(light => light.Settings).ToArray();
        return Task.Run(async () =>
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(1600));
            await Task.WhenAll(targets.Select(async light =>
            {
                try { await wiz.SetAsync(light, new { state = false }, timeout.Token, quick: true); }
                catch (Exception ex) when (IsLightingFailure(ex) || ex is OperationCanceledException)
                {
                    Trace.TraceWarning($"Could not black out WiZ lighting during shutdown: {ex.Message}");
                }
            }));
        });
    }
}
