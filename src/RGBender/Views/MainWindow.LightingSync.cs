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
    private enum LightingActivity { Screen, Music, SideTest }

    private volatile bool muteFanLedsDuringSync;
    private TaskCompletionSource? fanMuteChanged;

    private async void SyncClicked(object sender, RoutedEventArgs e) => await RunLightingAsync(LightingActivity.Screen);
    private async void MusicClicked(object sender, RoutedEventArgs e) => await RunLightingAsync(LightingActivity.Music);


    private async void TestClicked(object sender, RoutedEventArgs e) => await RunLightingAsync(LightingActivity.SideTest);

    private void FanLedsOffClicked(object sender, RoutedEventArgs e)
    {
        bool mute = FanLedsOffToggle.IsChecked == true;
        try
        {
            CurrentApp.SavePreferences(CurrentApp.Preferences with { FanLedsOffDuringSync = mute });
            muteFanLedsDuringSync = mute;
            fanMuteChanged?.TrySetResult();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            FanLedsOffToggle.IsChecked = muteFanLedsDuringSync;
            SetStatus($"Could not save the fan lighting option. {ex.Message}");
        }
    }

    private void ResumeScreenSyncIfReady()
    {
        bool assigned = AssignedLight(ScreenZone.Left)?.Reading is not null || AssignedLight(ScreenZone.Right)?.Reading is not null;
        if (!pendingScreenSync || closing || busy || lightingTask is not null || !assigned ||
            (muteFanLedsDuringSync && PcLighting.IsUpdating))
            return;

        pendingScreenSync = false;
        _ = RunLightingAsync(LightingActivity.Screen);
    }

    private async Task RunLightingAsync(LightingActivity mode)
    {
        if (closing || busy)
            return;

        bool usesFans = UsesMusic(mode) || (UsesScreen(mode) && muteFanLedsDuringSync);
        if (usesFans && PcLighting.IsApplying)
        {
            SetStatus("Wait for the current fan lighting change to finish.");
            return;
        }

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

        bool usesScreen = UsesScreen(mode);
        LightEntry[] targets = usesScreen || mode == LightingActivity.SideTest
            ? new[] { AssignedLight(ScreenZone.Left), AssignedLight(ScreenZone.Right) }.OfType<LightEntry>().ToArray()
            : lights.ToArray();
        if (mode == LightingActivity.SideTest ? targets.Length != 2 :
            targets.Length == 0 && (mode != LightingActivity.Music || !PcLighting.HasMappedOutputs))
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
            result = $"{operation} stopped.";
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

    private async Task RunScreenFanMuteAsync(CancellationToken token)
    {
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                fanMuteChanged = changed;
                if (!muteFanLedsDuringSync || !PcLighting.HasMappedOutputs)
                {
                    await changed.Task.WaitAsync(token);
                    continue;
                }
                if (PcLighting.IsUpdating)
                {
                    await Task.WhenAny(changed.Task, Task.Delay(125, token));
                    continue;
                }

                using var muteSession = CancellationTokenSource.CreateLinkedTokenSource(token);
                Task fans = PcLighting.RunSharedAsync(() => LightingSyncFrame.Solid(default, 0), turnOff: true, muteSession.Token);
                Task completed = await Task.WhenAny(fans, changed.Task.WaitAsync(muteSession.Token));
                muteSession.Cancel();
                try { await fans; }
                catch (OperationCanceledException) when (completed != fans || token.IsCancellationRequested) { }
                catch (Exception ex) when (IsLightingFailure(ex) || ex is OperationCanceledException)
                {
                    SetStatus($"Screen sync is still running. Could not change the fan LEDs. {ex.Message}");
                    await changed.Task.WaitAsync(token);
                }
            }
        }
        finally { fanMuteChanged = null; }
    }

    private static bool UsesMusic(LightingActivity mode) => mode == LightingActivity.Music;

    private static bool UsesScreen(LightingActivity mode) => mode == LightingActivity.Screen;

    private static string ActivityName(LightingActivity mode) => mode switch
    {
        LightingActivity.Screen => "Screen sync",
        LightingActivity.Music => "All lights sync",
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
        bool followsScreen = UsesScreen(mode);
        if (originals.Count == 0 && (mode != LightingActivity.Music || !fansMapped))
            throw new IOException(followsScreen ? "No assigned WiZ bulbs could be reached." : "No selected lights could be reached.");

        await using MusicCapture? music = UsesMusic(mode) ? new MusicCapture() : null;
        if (music is not null)
            await music.StartAsync(request);
        var changed = new HashSet<LightEntry>();
        screenSyncOriginals = originals;
        LightingSyncFrame shared = music?.ReadFrame() ?? LightingSyncFrame.Solid(new RgbColor(189, 168, 255));
        Task fanTask = followsScreen ? RunScreenFanMuteAsync(request)
            : fansMapped ? PcLighting.RunSharedAsync(ReadMusicFanFrame, turnOff: false, request)
            : Task.Delay(Timeout.Infinite, request);
        Task bulbTask = StreamFramesAsync();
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
                try { await RestoreLightsAsync(originals, changed); }
                finally { screenSyncOriginals = null; }
            }
        }



        LightingSyncFrame ReadMusicFanFrame()
        {
            LightingSyncFrame frame = Volatile.Read(ref shared);
            return muteFanLedsDuringSync ? frame with { Brightness = 0 } : frame;
        }

        async Task StreamFramesAsync()
        {
            var leftFilter = new ScreenColorFilter();
            var rightFilter = new ScreenColorFilter();
            var clock = Stopwatch.StartNew();
            var sent = new Dictionary<LightEntry, (RgbColor Color, int Brightness)>();
            var retryAfter = new Dictionary<LightEntry, TimeSpan>();
            int reportedRetries = 0;
            double previousSample = 0;
            string connected = $"{originals.Count} WiZ {(originals.Count == 1 ? "bulb" : "bulbs")}";
            string status = mode switch
            {
                LightingActivity.Screen => $"Following screen colors and brightness on {connected}.",
                _ => $"Following Windows audio on {connected}."
            };
            SetStatus(status);
            bool firstFrame = true;
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(music is null ? 160 : 100));
            do
            {
                request.ThrowIfCancellationRequested();
                LightingSyncFrame frame = music?.ReadFrame() ?? shared;
                SyncSettings settings = CurrentSyncSettings();
                if (followsScreen)
                {
                    var sample = await Task.Run(() => DesktopColorSampler.Capture(settings.EdgeWidth), request);
                    double elapsed = clock.Elapsed.TotalSeconds;
                    double retention = Math.Pow(settings.Smoothing / 100.0, Math.Max(0.001, elapsed - previousSample) / 0.15);
                    previousSample = elapsed;
                    frame = frame with
                    {
                        Left = ScreenColor(sample.Left, leftFilter, retention),
                        Right = ScreenColor(sample.Right, rightFilter, retention)
                    };
                }

                int leftBrightness = followsScreen ? LightingSyncFrame.ScreenBrightness(frame.Left, frame.Brightness) : frame.Brightness;
                int rightBrightness = followsScreen ? LightingSyncFrame.ScreenBrightness(frame.Right, frame.Brightness) : frame.Brightness;
                LightingSyncFrame previous = shared;
                if (frame != previous)
                    Volatile.Write(ref shared, frame);

                if (firstFrame || frame != previous)
                {
                    RgbColor leftPreview = followsScreen ? LightingSyncFrame.VividScreenColor(frame.Left) : frame.Left;
                    RgbColor rightPreview = followsScreen ? LightingSyncFrame.VividScreenColor(frame.Right) : frame.Right;
                    LeftSwatch.Background = BrushFor(EffectColors.Blend(default, leftPreview, leftBrightness / 100.0));
                    RightSwatch.Background = BrushFor(EffectColors.Blend(default, rightPreview, rightBrightness / 100.0));
                    SyncBrightnessHint.Text = followsScreen
                        ? $"WiZ left {ScreenSideBrightness(frame.Left, leftBrightness)} · Right {ScreenSideBrightness(frame.Right, rightBrightness)}"
                        : $"Music brightness {frame.Brightness}%";
                    firstFrame = false;
                }

                await Task.WhenAll(originals.Keys.Select(async light =>
                {
                    bool right = light.Zone == ScreenZone.Right;
                    RgbColor color = right ? frame.Right : frame.Left;
                    int brightness = right ? rightBrightness : leftBrightness;
                    bool retrying = retryAfter.TryGetValue(light, out TimeSpan retryAt);
                    if (retrying && clock.Elapsed < retryAt)
                        return;

                    bool hasLast = sent.TryGetValue(light, out var last);
                    if (!retrying && hasLast && last.Brightness == brightness &&
                        (brightness == 0 || ColorDistance(last.Color, color) < 4))
                        return;

                    bool isOn = brightness > 0;
                    bool wasOn = hasLast ? last.Brightness > 0 : originals[light].IsOn;
                    if (isOn || wasOn || retrying)
                    {
                        changed.Add(light);
                        object command = !isOn ? new { state = false } : followsScreen
                            ? WizClient.ScreenColorCommand(color, brightness) : WizClient.SyncColorCommand(color, brightness);
                        using var budget = CancellationTokenSource.CreateLinkedTokenSource(request);
                        budget.CancelAfter(TimeSpan.FromMilliseconds(320));
                        WizReading before;
                        try
                        {
                            before = await wiz.SetAsync(light.Settings, command, budget.Token, quick: true);
                            retryAfter.Remove(light);
                        }
                        catch (Exception ex) when (!request.IsCancellationRequested &&
                            ex is (IOException or SocketException or OperationCanceledException))
                        {
                            retryAfter[light] = clock.Elapsed + TimeSpan.FromMilliseconds(650);
                            return;
                        }

                        if (light.Reading?.IsOn != isOn)
                        {
                            light.Update(isOn ? before with { IsOn = true, Color = color, Brightness = Math.Max(10, brightness), Scene = 0 }
                                : before with { IsOn = false });
                            UpdateControls();
                        }
                    }
                    sent[light] = (color, brightness);
                }));

                if (reportedRetries != retryAfter.Count)
                {
                    reportedRetries = retryAfter.Count;
                    SetStatus(reportedRetries == 0 ? status : $"{status} Reconnecting to {reportedRetries} WiZ {(reportedRetries == 1 ? "bulb" : "bulbs")}…");
                }
            }
            while (await timer.WaitForNextTickAsync(request));
        }
    }

    private static RgbColor ScreenColor(RgbColor sample, ScreenColorFilter filter, double retention) =>
        filter.Add(sample, sample == default ? 0 : retention);
    private static string ScreenSideBrightness(RgbColor color, int brightness) =>
        color == default ? "dark / blocked" : $"{brightness}%";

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
