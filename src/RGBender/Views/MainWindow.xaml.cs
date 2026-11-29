using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Net.NetworkInformation;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace RGBender;

public partial class MainWindow : Window
{
    private const int LegacyRazerTabIndex = 2;
    private readonly ObservableCollection<LightEntry> lights = [];
    private readonly WizClient wiz = new();
    private readonly SettingsStore store = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly DispatcherTimer refreshTimer = new() { Interval = TimeSpan.FromSeconds(12) };
    private bool busy;
    private bool closing;
    private bool exitRequested;
    private bool exitCompleted;
    private bool initialized;
    private bool pendingScreenSync;
    private readonly HashSet<string> pendingLights = new(StringComparer.Ordinal);
    private WindowState visibleState = WindowState.Normal;
    private TrayIcon? tray;
    private readonly DispatcherTimer syncSaveTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private static App CurrentApp => (App)Application.Current;
    private CancellationTokenSource? refreshCancellation;
    private CancellationTokenSource? lightingCancellation;
    private Task? lightingTask;
    private Dictionary<LightEntry, WizReading>? screenSyncOriginals;
    private bool testingSides;
    private static readonly RgbColor LeftTestColor = new(255, 112, 0);
    private static readonly RgbColor RightTestColor = new(20, 80, 255);
    private string? restoreWarning;
    private SyncSettings savedSync = new();

    public MainWindow()
    {
        InitializeComponent();
        LightList.ItemsSource = lights;
        refreshTimer.Tick += async (_, _) => await RefreshAutomaticallyAsync();
        syncSaveTimer.Tick += (_, _) => { syncSaveTimer.Stop(); SaveSyncPreferences(); };
        foreach (Slider slider in new[] { SyncBrightness, Smoothing, EdgeWidth })
            slider.ValueChanged += (_, _) =>
            {
                if (initialized && !closing)
                {
                    syncSaveTimer.Stop();
                    syncSaveTimer.Start();
                }
            };
        UpdateControls();
    }

    private LightEntry? SelectedLight => LightList.SelectedItem as LightEntry;

    internal async Task InitializeAsync()
    {
        if (initialized)
            return;

        tray = new TrayIcon(this) { Visible = CurrentApp.Preferences.KeepInTray };
        if (CurrentApp.PreferencesWarning is { } warning)
            SetStatus(warning);

        LightingState state = new([], [], null, new());
        try { state = store.LoadActive(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        { SetStatus($"Could not load saved lighting. {ex.Message}"); }
        LoadLightingControls(state);
        // Keep the saved tab numbering so existing preferences still open the intended page.
        int savedTab = CurrentApp.Preferences.SelectedTab;
        int visibleTab = savedTab switch
        {
            LegacyRazerTabIndex => LegacyRazerTabIndex - 1,
            > LegacyRazerTabIndex => savedTab - 1,
            _ => savedTab
        };
        MainTabs.SelectedIndex = Math.Clamp(visibleTab, 0, MainTabs.Items.Count - 1);
        initialized = true;
        Task restoreFans = PcLighting.RestoreAsync(state.Fans);
        if (lights.Count > 0)
            await RefreshAutomaticallyAsync();
        if (!closing)
            refreshTimer.Start();
        await restoreFans;
        if (!closing)
            await ActivateSelectedTabAsync();
    }

    private async void WindowClosing(object? sender, CancelEventArgs e)
    {
        if (exitCompleted)
            return;

        e.Cancel = true;
        if (!exitRequested && CurrentApp.Preferences.KeepInTray)
        {
            HideToTray();
            return;
        }
        if (closing)
            return;

        Task blackout = PrepareExit(windowsEnding: false);
        Task restoreLights = lightingTask ?? Task.CompletedTask;
        try { await restoreLights; }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or SocketException or OperationCanceledException) { }
        await blackout;
        await Dispatcher.Yield(DispatcherPriority.Background);
        tray?.Dispose();
        exitCompleted = true;
        Close();
    }

    private Task PrepareExit(bool windowsEnding)
    {
        closing = true;
        refreshTimer.Stop();
        syncSaveTimer.Stop();
        SaveSyncPreferences();
        lightingCancellation?.Cancel();
        HardwareMonitor.Close();
        lifetime.Cancel();
        return PcLighting.CloseAsync(windowsEnding && CurrentApp.Preferences.FanBlackout);
    }

    internal void HandleSessionEnding()
    {
        if (!closing)
            PrepareExit(windowsEnding: true).GetAwaiter().GetResult();
        tray?.Dispose();
        tray = null;
    }

    internal void RequestExit()
    {
        if (closing)
            return;
        exitRequested = true;
        Close();
    }

    internal void ShowFromTray()
    {
        if (closing)
            return;
        ShowInTaskbar = true;
        Show();
        WindowState = visibleState;
        Activate();
    }

    private void HideToTray()
    {
        SaveSyncPreferences();
        ShowInTaskbar = false;
        Hide();
    }

    private void WindowStateChanged(object? sender, EventArgs e)
    {
        if (WindowState != WindowState.Minimized)
            visibleState = WindowState;
        else if (initialized && !closing && CurrentApp.Preferences.KeepInTray)
            HideToTray();
    }

    internal void UpdateTray()
    {
        if (tray is not null)
            tray.Visible = CurrentApp.Preferences.KeepInTray;
    }

    private async void TabChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!initialized || closing || !ReferenceEquals(e.Source, MainTabs))
            return;

        int tab = MainTabs.SelectedIndex;
        SavePreferences(CurrentApp.Preferences with { SelectedTab = tab >= LegacyRazerTabIndex ? tab + 1 : tab });
        await ActivateSelectedTabAsync();
    }

    private async Task ActivateSelectedTabAsync()
    {
        if (ReferenceEquals(MainTabs.SelectedItem, PcLightingTab) && PcLighting is not null)
            await PcLighting.ActivateAsync();
    }

    private async void DiscoverClicked(object sender, RoutedEventArgs e) =>
        await RunDeviceActionAsync(() => RefreshAsync(discoverNew: true, lifetime.Token));

    private async void AddClicked(object sender, RoutedEventArgs e) => await RunDeviceActionAsync(AddAsync);

    private async void IpInputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await RunDeviceActionAsync(AddAsync);
        }
    }

    private async Task AddAsync()
    {
        if (!WizClient.TryLocalAddress(IpInput.Text, out IPAddress? ip))
        {
            SetStatus("Enter a private IPv4 address from your local network.");
            return;
        }

        SetStatus("Checking the light…");
        if (await wiz.ProbeAsync(ip!, lifetime.Token) is not { } reading)
        {
            SetStatus("No WiZ light replied. Check the IP address and the WiZ local communication setting.");
            return;
        }

        LightList.SelectedItem = Upsert(reading);
        IpInput.Clear();
        LoadSelectedLight();
        SaveLights();
        SetStatus("WiZ light added.");
    }

    private async Task RefreshAutomaticallyAsync()
    {
        if (busy || closing || lightingTask is not null || refreshCancellation is not null || lights.Count == 0)
            return;

        using var refresh = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        refreshCancellation = refresh;
        try
        {
            await RefreshAsync(discoverNew: false, refresh.Token);
            await RestorePendingLightsAsync(refresh.Token);
        }
        catch (OperationCanceledException) when (refresh.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is IOException or SocketException or NetworkInformationException or UnauthorizedAccessException or JsonException)
        {
            // Keep background failures quiet. A manual refresh can report the error.
        }
        finally
        {
            refreshCancellation = null;
            if (!closing)
                UpdateControls();
        }

        if (pendingScreenSync && !closing && (AssignedLight(ScreenZone.Left)?.Reading is not null ||
            AssignedLight(ScreenZone.Right)?.Reading is not null))
        {
            pendingScreenSync = false;
            _ = RunLightingAsync(testSides: false);
        }
    }

    private async Task RefreshAsync(bool discoverNew, CancellationToken cancellationToken)
    {
        if (discoverNew)
            SetStatus("Discovering WiZ lights…");
        if (!discoverNew && lights.Count == 0)
            return;

        var before = lights.Select(light => light.Settings).ToArray();
        var probes = await Task.WhenAll(lights.Select(async light =>
        {
            WizReading? reading = await wiz.ProbeAsync(IPAddress.Parse(light.Settings.Address), cancellationToken);
            return (Light: light, Reading: reading?.Id == light.Settings.Id ? reading : null);
        }));

        cancellationToken.ThrowIfCancellationRequested();
        bool hadOffline = probes.Any(probe => probe.Reading is null);
        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (var probe in probes)
        {
            bool newlyOnline = probe.Light.Reading is null && probe.Reading is not null;
            probe.Light.Update(probe.Reading);
            if (probe.Reading is { } reading)
                found.Add(reading.Id);
            if (newlyOnline && ReferenceEquals(probe.Light, SelectedLight))
                LoadSelectedOutput(probe.Reading!);
        }

        if (discoverNew || hadOffline)
        {
            var discovered = await wiz.DiscoverAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            foreach (WizReading reading in discovered)
            {
                if (discoverNew || lights.Any(light => light.Settings.Id == reading.Id))
                {
                    LightEntry? existing = lights.FirstOrDefault(light => light.Settings.Id == reading.Id);
                    bool newlyOnline = existing?.Reading is null;
                    LightEntry light = Upsert(reading);
                    found.Add(reading.Id);
                    if (newlyOnline && ReferenceEquals(light, SelectedLight))
                        LoadSelectedOutput(reading);
                }
            }
        }

        if (LightList.SelectedIndex < 0 && lights.Count > 0)
            LightList.SelectedIndex = 0;

        if (!before.SequenceEqual(lights.Select(light => light.Settings)))
            SaveLights();

        if (discoverNew)
        {
            SetStatus(found.Count switch
            {
                0 => "No WiZ lights replied. Check that local communication is enabled, or add a bulb by IP.",
                1 => "1 WiZ light online.",
                _ => $"{found.Count} WiZ lights online."
            });
        }
    }

    private LightEntry Upsert(WizReading reading)
    {
        LightEntry? light = lights.FirstOrDefault(item => item.Settings.Id == reading.Id);
        if (light is null)
        {
            light = new LightEntry(new SavedLight(reading.Id, $"WiZ {reading.Id[^4..].ToUpperInvariant()}",
                ScreenZone.Unassigned, reading.Address.ToString()));
            light.Update(reading);
            lights.Add(light);
        }
        else
        {
            light.Update(reading);
        }

        return light;
    }

    private void LightSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        LoadSelectedLight();
        UpdateControls();
    }

    private void LoadSelectedLight()
    {
        if (SelectedLight is not { } light)
            return;

        NameInput.Text = light.Name;
        ZoneNone.IsChecked = light.Zone == ScreenZone.Unassigned;
        ZoneLeft.IsChecked = light.Zone == ScreenZone.Left;
        ZoneRight.IsChecked = light.Zone == ScreenZone.Right;
        if (light.Reading is { } reading)
            LoadSelectedOutput(reading);
        else
        {
            ColorInput.ColorHex = EffectColors.Validate(light.Settings.Color, "#BDA8FF");
            Brightness.Value = Math.Clamp(light.Settings.Brightness ?? 65, 10, 100);
        }
    }

    private void LoadSelectedOutput(WizReading reading)
    {
        ColorInput.ColorHex = reading.Color?.Hex ?? EffectColors.Validate(SelectedLight?.Settings.Color, "#BDA8FF");
        Brightness.Value = reading.Brightness;
    }

    private async void SaveClicked(object sender, RoutedEventArgs e) => await RunDeviceActionAsync(() =>
    {
        if (SelectedLight is not { } light)
            return Task.CompletedTask;

        string name = NameInput.Text.Trim();
        if (name.Length == 0)
        {
            SetStatus("Enter a name for this light.");
            return Task.CompletedTask;
        }

        ScreenZone zone = ZoneLeft.IsChecked == true ? ScreenZone.Left
            : ZoneRight.IsChecked == true ? ScreenZone.Right : ScreenZone.Unassigned;
        LightEntry? displaced = zone == ScreenZone.Unassigned ? null : AssignedLight(zone);
        bool changesOtherLight = displaced is not null && displaced != light;
        ScreenZone otherZone = light.Zone == zone ? ScreenZone.Unassigned : light.Zone;
        var updated = lights.ToDictionary(item => item, item => item == light
            ? item.Settings with { Name = name, Zone = zone }
            : changesOtherLight && item == displaced ? item.Settings with { Zone = otherZone } : item.Settings);
        SaveAssignments(updated);

        SetStatus(changesOtherLight
            ? otherZone == ScreenZone.Unassigned
                ? $"Assigned {name} to {zone}. {displaced!.Name} is unassigned."
                : $"Assigned {name} to {zone} and {displaced!.Name} to {otherZone}."
            : $"Saved {name}.");
        return Task.CompletedTask;
    });

    private async void SwapClicked(object sender, RoutedEventArgs e) => await RunDeviceActionAsync(() =>
    {
        if (AssignedLight(ScreenZone.Left) is not { } left || AssignedLight(ScreenZone.Right) is not { } right)
            return Task.CompletedTask;

        var updated = lights.ToDictionary(light => light, light => light.Settings);
        updated[left] = left.Settings with { Zone = ScreenZone.Right };
        updated[right] = right.Settings with { Zone = ScreenZone.Left };
        SaveAssignments(updated);
        LoadSelectedLight();
        SetStatus($"Swapped sides. {right.Name} is left and {left.Name} is right.");
        return Task.CompletedTask;
    });

    private LightEntry? AssignedLight(ScreenZone zone) => lights.FirstOrDefault(light => light.Zone == zone);

    private void SaveAssignments(Dictionary<LightEntry, SavedLight> updated)
    {
        store.SaveLights(updated.Values);
        foreach ((LightEntry light, SavedLight settings) in updated)
        {
            if (light.Settings != settings)
                light.Configure(settings);
        }
    }

    private async void PowerClicked(object sender, RoutedEventArgs e)
    {
        if (SelectedLight?.Reading is not { } state)
            return;

        bool turnOn = !state.IsOn;
        await SendAsync(new { state = turnOn }, turnOn ? "switched on" : "switched off",
            reading => reading with { IsOn = turnOn });
    }

    private void PresetClicked(object sender, RoutedEventArgs e) => ColorInput.ColorHex = (string)((Button)sender).Tag;

    private async void ApplyClicked(object sender, RoutedEventArgs e)
    {
        if (!RgbColor.TryParse(ColorInput.ColorHex, out RgbColor color))
        {
            SetStatus("Pick a color first.");
            return;
        }

        int brightness = (int)Brightness.Value;
        await SendAsync(WizClient.ColorCommand(color, brightness), "updated",
            reading => reading with { IsOn = true, Color = color, Brightness = brightness, Scene = 0,
                Temperature = null, CoolWhite = 0, WarmWhite = 0 });
    }

    private async void BrightnessClicked(object sender, RoutedEventArgs e)
    {
        int brightness = (int)Brightness.Value;
        await SendAsync(new { dimming = brightness }, "brightness updated",
            reading => reading with { Brightness = brightness });
    }

    private async Task SendAsync(object command, string outcome, Func<WizReading, WizReading> onSuccess)
    {
        if (SelectedLight is not { Reading: not null } light)
            return;

        await RunDeviceActionAsync(async () =>
        {
            WizReading before = await wiz.SetAsync(light.Settings, command, lifetime.Token);
            WizReading nextReading = onSuccess(before);
            light.Update(nextReading);
            SavedLight next = light.Settings.WithAppearance(nextReading);
            store.SaveLights(lights.Select(item => ReferenceEquals(item, light) ? next : item.Settings));
            light.Configure(next);
            pendingLights.Remove(next.Id);
            SetStatus($"{light.Name} {outcome}.");
        });
    }

    private async Task RunDeviceActionAsync(Func<Task> action)
    {
        if (busy || lightingTask is not null || closing)
            return;

        refreshCancellation?.Cancel();
        busy = true;
        UpdateControls();
        try
        {
            await action();
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or SocketException or NetworkInformationException)
        {
            SetStatus(ex.Message);
        }
        finally
        {
            busy = false;
            if (!closing)
                UpdateControls();
        }
    }

    private async void SyncClicked(object sender, RoutedEventArgs e)
    {
        if (!testingSides)
        {
            pendingScreenSync = false;
            try { store.SaveScreenSync(lightingTask is null); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            { SetStatus($"Could not save screen sync. {ex.Message}"); return; }
        }
        await RunLightingAsync(testSides: false);
    }

    private void SavePreferences(AppPreferences preferences)
    {
        try { CurrentApp.SavePreferences(preferences); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        { SetStatus($"Could not save settings. {ex.Message}"); }
    }

    private async void TestClicked(object sender, RoutedEventArgs e) => await RunLightingAsync(testSides: true);

    private async Task RunLightingAsync(bool testSides)
    {
        string operation = testSides ? "Side test" : "Screen sync";
        if (lightingTask is not null)
        {
            lightingCancellation?.Cancel();
            SetStatus($"Stopping {operation.ToLowerInvariant()}…");
            UpdateControls();
            return;
        }

        LightEntry[] targets = new[] { AssignedLight(ScreenZone.Left), AssignedLight(ScreenZone.Right) }
            .OfType<LightEntry>().Where(light => light.Reading is not null).ToArray();
        if (targets.Length < (testSides ? 2 : 1))
            return;

        refreshCancellation?.Cancel();
        using var cancellation = new CancellationTokenSource();
        testingSides = testSides;
        lightingCancellation = cancellation;
        lightingTask = testSides ? RunSideTestAsync(targets, cancellation.Token) : RunSyncAsync(targets, cancellation.Token);
        UpdateControls();

        string result;
        try
        {
            await lightingTask;
            result = testSides ? "Both bulbs confirmed the test colors." : "Screen sync stopped.";
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            result = $"{operation} stopped.";
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or SocketException)
        {
            result = $"{operation} stopped. {ex.Message}";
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

    private async Task RunSideTestAsync(LightEntry[] targets, CancellationToken cancellationToken)
    {
        await Task.Yield();
        var originals = await ReadStatesAsync(targets, cancellationToken);
        if (originals.Count != 2)
            throw new IOException("Both assigned lights must be available.");

        var changed = new HashSet<LightEntry>();
        try
        {
            LeftSwatch.Background = BrushFor(LeftTestColor);
            RightSwatch.Background = BrushFor(RightTestColor);
            SetStatus("Testing both sides. Left is amber and right is blue.");

            await Task.WhenAll(targets.Select(async light =>
            {
                RgbColor color = light.Zone == ScreenZone.Left ? LeftTestColor : RightTestColor;
                changed.Add(light);
                await wiz.SetAsync(light.Settings, WizClient.ColorCommand(color, 30), cancellationToken);
                var reading = await wiz.ProbeAsync(IPAddress.Parse(light.Settings.Address), cancellationToken);
                if (reading?.Id != light.Settings.Id || !reading.IsOn || reading.Color != color)
                    throw new IOException($"{light.Name} did not confirm the test color.");

                light.Update(reading);
            }));
            UpdateControls();

            await Task.Delay(TimeSpan.FromSeconds(7), cancellationToken);
        }
        finally
        {
            await RestoreLightsAsync(originals, changed);
        }
    }

    private async Task<Dictionary<LightEntry, WizReading>> ReadStatesAsync(LightEntry[] targets, CancellationToken cancellationToken)
    {
        var originals = new Dictionary<LightEntry, WizReading>();
        foreach (LightEntry target in targets)
        {
            WizReading? state = await wiz.ProbeAsync(IPAddress.Parse(target.Settings.Address), cancellationToken);
            if (state?.Id == target.Settings.Id)
                originals.Add(target, state);
        }

        return originals;
    }

    private async Task RunSyncAsync(LightEntry[] targets, CancellationToken cancellationToken)
    {
        await Task.Yield();
        var originals = await ReadStatesAsync(targets, cancellationToken);
        var changed = new HashSet<LightEntry>();
        screenSyncOriginals = originals;
        var lastSent = new Dictionary<LightEntry, (RgbColor Color, int Brightness)>();
        var leftFilter = new ScreenColorFilter();
        var rightFilter = new ScreenColorFilter();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        double previousSample = 0;
        try
        {
            if (originals.Count == 0)
                throw new IOException("No assigned light was reachable.");

            SetStatus($"Following the primary display on {originals.Count} {(originals.Count == 1 ? "light" : "lights")}.");
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(160));
            do
            {
                cancellationToken.ThrowIfCancellationRequested();
                SyncSettings settings = CurrentSyncSettings();
                var sampled = await Task.Run(() => DesktopColorSampler.Capture(settings.EdgeWidth), cancellationToken);
                int brightness = settings.Brightness;
                double elapsed = clock.Elapsed.TotalSeconds;
                double retention = Math.Pow(settings.Smoothing / 100.0, Math.Max(0.001, elapsed - previousSample) / 0.3);
                previousSample = elapsed;
                RgbColor left = leftFilter.Add(sampled.Left, retention);
                RgbColor right = rightFilter.Add(sampled.Right, retention);
                LeftSwatch.Background = BrushFor(left);
                RightSwatch.Background = BrushFor(right);

                await Task.WhenAll(originals.Keys.Select(async light =>
                {
                    RgbColor color = light.Zone == ScreenZone.Left ? left : right;
                    // A black sample can also mean the desktop is locked or the content is protected.
                    if (Math.Max(color.Red, Math.Max(color.Green, color.Blue)) < 4)
                        return;

                    var update = (Color: color, Brightness: brightness);
                    if (lastSent.TryGetValue(light, out var last) && last.Brightness == brightness &&
                        ColorDistance(last.Color, color) < 4)
                        return;

                    changed.Add(light);
                    WizReading before = await wiz.SetAsync(light.Settings, WizClient.ColorCommand(color, brightness),
                        cancellationToken, quick: true);
                    lastSent[light] = update;
                    if (light.Reading?.IsOn != true)
                    {
                        light.Update(before with { IsOn = true, Color = color, Brightness = brightness, Scene = 0 });
                        UpdateControls();
                    }
                }));
            }
            while (await timer.WaitForNextTickAsync(cancellationToken));
        }
        finally
        {
            await RestoreLightsAsync(originals, changed);
            screenSyncOriginals = null;
        }
    }

    private async Task RestoreLightsAsync(Dictionary<LightEntry, WizReading> originals, HashSet<LightEntry> changed)
    {
        using var restoreDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var failures = await Task.WhenAll(changed.Select(async light =>
        {
            WizReading original = originals[light];
            try
            {
                try
                {
                    await wiz.SetAsync(light.Settings, WizClient.RestoreCommand(original with { IsOn = true }), restoreDeadline.Token);
                }
                finally
                {
                    if (!original.IsOn)
                    {
                        // Restore the color first, then return an originally off light to off.
                        await wiz.SetAsync(light.Settings, new { state = false }, restoreDeadline.Token);
                    }
                }

                light.Update(original);
                return null;
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException)
            {
                return light.Name;
            }
        }));

        LeftSwatch.SetResourceReference(Border.BackgroundProperty, "LeftMarker");
        RightSwatch.SetResourceReference(Border.BackgroundProperty, "RightMarker");
        string[] names = failures.OfType<string>().ToArray();
        if (names.Length > 0)
            restoreWarning = $"Could not restore {string.Join(", ", names)}.";
    }

    private void SetStatus(string message)
    {
        StatusText.Text = restoreWarning is { } warning ? $"{message} {warning}" : message;
        restoreWarning = null;
    }

    private sealed class ScreenColorFilter
    {
        private (double Red, double Green, double Blue)? previous;

        public RgbColor Add(RgbColor current, double retention)
        {
            double Mix(double last, byte next) => next + (last - next) * retention;
            var value = previous is { } last ? (Red: Mix(last.Red, current.Red), Green: Mix(last.Green, current.Green),
                Blue: Mix(last.Blue, current.Blue)) : (Red: (double)current.Red, Green: (double)current.Green, Blue: (double)current.Blue);
            previous = value;
            return new RgbColor((byte)Math.Round(value.Red), (byte)Math.Round(value.Green), (byte)Math.Round(value.Blue));
        }
    }

    private static int ColorDistance(RgbColor a, RgbColor b) =>
        Math.Abs(a.Red - b.Red) + Math.Abs(a.Green - b.Green) + Math.Abs(a.Blue - b.Blue);

    private static Brush BrushFor(RgbColor color) => new SolidColorBrush(Color.FromRgb(color.Red, color.Green, color.Blue));

    private SyncSettings CurrentSyncSettings() => new((int)SyncBrightness.Value, (int)Smoothing.Value, (int)EdgeWidth.Value);

    private void SaveSyncPreferences()
    {
        SyncSettings settings = CurrentSyncSettings();
        if (settings == savedSync)
            return;

        try
        {
            store.SaveSync(settings);
            savedSync = settings;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            if (!closing)
                SetStatus($"Could not save screen sync settings. {ex.Message}");
        }
    }

    private void SaveLights() => store.SaveLights(lights.Select(light => light.Settings));

    private void UpdateControls()
    {
        bool editing = !busy && lightingTask is null && !closing;
        bool hasSelection = SelectedLight is not null;
        DiscoverButton.IsEnabled = AddButton.IsEnabled = LightList.IsEnabled = editing;
        LightDetails.IsEnabled = editing;
        LightDetails.Visibility = hasSelection ? Visibility.Visible : Visibility.Collapsed;
        EmptyDetails.Visibility = hasSelection ? Visibility.Collapsed : Visibility.Visible;
        EmptyLights.Visibility = lights.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        LightCommandPanel.IsEnabled = PowerButton.IsEnabled = SelectedLight?.Reading is not null;
        LightHeading.Text = SelectedLight?.Name ?? "";
        LightHeading.ToolTip = SelectedLight?.Name;
        LightAddress.Text = SelectedLight is { } light ? $"{light.Settings.Address} · {light.Connection}" : "";
        PowerButton.Content = SelectedLight?.Reading?.IsOn == true ? "Turn _off" : "Turn _on";

        LightEntry? left = AssignedLight(ScreenZone.Left);
        LightEntry? right = AssignedLight(ScreenZone.Right);
        LeftAssignment.Text = DescribeAssignment(left);
        RightAssignment.Text = DescribeAssignment(right);
        LeftAssignment.ToolTip = LeftAssignment.Text;
        RightAssignment.ToolTip = RightAssignment.Text;
        bool active = lightingTask is not null;
        bool canStop = active && !closing && lightingCancellation?.IsCancellationRequested != true;
        SyncButton.Content = active && !testingSides ? "Stop s_ync" : "Start s_ync";
        TestButton.Content = active && testingSides ? "Stop _test" : "_Test sides";
        SyncButton.IsEnabled = (editing && (left?.Reading is not null || right?.Reading is not null)) || (canStop && !testingSides);
        TestButton.IsEnabled = (editing && left?.Reading is not null && right?.Reading is not null) || (canStop && testingSides);
        SwapButton.IsEnabled = editing && left is not null && right is not null;
    }

    private static string DescribeAssignment(LightEntry? light) => light is null
        ? "Unassigned"
        : light.Reading is null ? $"{light.Name} · Offline" : light.Name;
}
