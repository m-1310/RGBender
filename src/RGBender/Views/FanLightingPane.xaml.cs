using System.Globalization;
using System.IO;
using System.Net.Sockets;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace RGBender;

public partial class FanLightingPane : UserControl
{
    private readonly SettingsStore settings = new();
    private readonly CancellationTokenSource lifetime = new();
    private List<FanOutput> outputs = [];
    private RgbController? board;
    private OpenRgbClient? client;
    private bool busy;
    private bool refreshed;
    private CancellationTokenSource? animation;
    private Task? activeAnimation;
    private Task? animationFrames;
    private Task? sharedFrames;
    private bool sharedControl;

    public FanLightingPane()
    {
        InitializeComponent();
        UpdateSpeedSummary((int)Speed.Value);
        UpdateEffectControls();
        UpdateControls();
    }

    internal bool IsUpdating => busy || sharedControl;
    internal bool HasMappedOutputs => outputs.Count > 0;

    private void SharedLightingClicked(object sender, RoutedEventArgs e) =>
        (Window.GetWindow(this) as MainWindow)?.ShowSharedLighting();

    internal async Task<bool> RestoreAsync(IReadOnlyList<FanOutput> desired)
    {
        bool restored = false;
        await RunAsync(async () =>
        {
            await StopAnimationAsync();
            outputs = desired.ToList();
            UpdateLists();
            FanOutput[] saved = outputs.Where(output => output.HasColor).ToArray();
            if (saved.Length == 0)
            {
                restored = true;
                return;
            }

            await ReadHeadersAsync();
            FanOutput[] available = saved.Where(output => board?.Zones.Any(zone =>
                IsFanHeader(zone) && zone.Name == output.Header) == true).ToArray();
            try
            {
                foreach (FanOutput output in available)
                    await ApplyOutputAsync(output);
            }
            finally { StartAnimation(); }

            restored = available.Length == saved.Length;
            Status.Text = restored ? "Saved fan lighting restored." :
                $"Unavailable fan outputs: {string.Join(", ", saved.Except(available).Select(output => output.Name))}.";
        });
        return restored;
    }

    internal async Task ActivateAsync()
    {
        if (!refreshed)
            await RunAsync(ReadHeadersAsync);
    }

    private async void RefreshClicked(object sender, RoutedEventArgs e) => await RunAsync(ReadHeadersAsync);

    private async Task ReadHeadersAsync()
    {
        Status.Text = "Reading fan lighting headers…";
        client = await ((App)Application.Current).Engine.ConnectAsync(lifetime.Token);
        var controllers = await client.DiscoverAsync(lifetime.Token);
        board = controllers.FirstOrDefault(device => device.Kind == 0 &&
            device.Vendor.Equals("Gigabyte", StringComparison.OrdinalIgnoreCase) && device.Zones.Any(IsFanHeader));
        refreshed = true;
        UpdateLists((OutputList.SelectedItem as FanOutput)?.Header);
        Status.Text = board is null ? "No supported Gigabyte fan lighting controller detected." :
            $"{board.Zones.Count(IsFanHeader)} RGB headers detected. Map the headers your fans use.";
    }

    private static bool IsFanHeader(RgbZone zone) =>
        (zone.Name.StartsWith("D_LED", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(zone.Name.AsSpan(5), NumberStyles.None, CultureInfo.InvariantCulture, out _)) ||
        (zone.Name.StartsWith("LED_C", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(zone.Name.AsSpan(5), NumberStyles.None, CultureInfo.InvariantCulture, out _));

    private void UpdateLists(string? selectedHeader = null)
    {
        OutputList.ItemsSource = outputs.ToArray();
        OutputList.SelectedItem = outputs.FirstOrDefault(output => output.Header == selectedHeader) ?? outputs.FirstOrDefault();
        EmptyOutputs.Visibility = outputs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        MappingPanel.IsExpanded = outputs.Count == 0;
        HeaderList.ItemsSource = board?.Zones.Where(zone => IsFanHeader(zone) &&
            (zone.LedCount != 0 || zone.MaxLeds != 0) && outputs.All(output => output.Header != zone.Name)).ToArray();
        HeaderList.DisplayMemberPath = "Label";
        if (HeaderList.Items.Count > 0)
            HeaderList.SelectedIndex = 0;
        UpdateControls();
    }

    private void OutputChanged(object sender, SelectionChangedEventArgs e)
    {
        if (OutputList.SelectedItem is FanOutput output)
        {
            EditorTitle.Text = output.Name;
            ColorInput.ColorHex = output.Color;
            SecondColorInput.ColorHex = output.SecondColor;
            Brightness.Value = output.Brightness;
            Speed.Value = output.Speed;
            Smoothness.Value = output.Smoothness;
            foreach (RadioButton button in EffectButtons.Children.OfType<RadioButton>())
                button.IsChecked = Equals(button.Tag, output.Effect.ToString());
            UpdateEffectControls();
        }
        else
        {
            EditorTitle.Text = "Fan color";
        }
        UpdateControls();
    }

    private void HeaderChanged(object sender, SelectionChangedEventArgs e)
    {
        var zone = HeaderList.SelectedItem as RgbZone;
        CountPanel.Visibility = zone is not null && zone.MinLeds != zone.MaxLeds ? Visibility.Visible : Visibility.Collapsed;
        LedCount.Text = zone is { LedCount: > 0 } ? zone.LedCount.ToString(CultureInfo.InvariantCulture) : "";
        CountHint.Text = zone is not null ? $"Enter the actual LED count ({Math.Max(1u, zone.MinLeds)}–{zone.MaxLeds})." : "";
        UpdateControls();
    }

    private void UpdateControls()
    {
        bool ready = !IsUpdating && !lifetime.IsCancellationRequested;
        RefreshButton.IsEnabled = OutputList.IsEnabled = MappingPanel.IsEnabled = ready;
        AddButton.IsEnabled = ready && HeaderList.SelectedItem is RgbZone && board is not null;
        Editor.IsEnabled = ready && OutputList.SelectedItem is FanOutput;
    }

    private FanEffect SelectedEffect => EffectButtons?.Children.OfType<RadioButton>()
        .FirstOrDefault(button => button.IsChecked == true)?.Tag is string name && Enum.TryParse(name, out FanEffect effect)
        ? effect : FanEffect.Static;

    private void SpeedChanged(object sender, RoutedPropertyChangedEventArgs<double> e) =>
        UpdateSpeedSummary((int)e.NewValue);

    private void UpdateSpeedSummary(int speed)
    {
        if (SpeedSummary is null)
            return;

        double seconds = FanOutput.CycleSeconds(speed);
        string duration = seconds >= 60 ? $"{seconds / 60:0.##} min" : $"{seconds:0.#} s";
        SpeedSummary.Text = $"Effect speed {speed}% · {duration} per cycle";
    }

    private void EffectChanged(object sender, RoutedEventArgs e) => UpdateEffectControls();

    private void UpdateEffectControls()
    {
        if (ColorOptions is null || Brightness is null || SpeedOptions is null)
            return;

        FanEffect effect = SelectedEffect;
        ColorOptions.IsEnabled = effect is not (FanEffect.Off or FanEffect.Spectrum);
        AlternateColor.Visibility = effect is FanEffect.ColorFade or FanEffect.Chase or FanEffect.Wave ? Visibility.Visible : Visibility.Collapsed;
        Brightness.IsEnabled = effect != FanEffect.Off;
        SpeedOptions.IsEnabled = effect is not (FanEffect.Off or FanEffect.Static);
    }

    private void PresetClicked(object sender, RoutedEventArgs e) => ColorInput.ColorHex = (string)((Button)sender).Tag;

    private async void AddClicked(object sender, RoutedEventArgs e)
    {
        if (HeaderList.SelectedItem is not RgbZone zone || board is null || client is null)
            return;
        string name = OutputName.Text.Trim();
        if (name.Length == 0)
            name = $"Fan {outputs.Count + 1}";

        uint count = zone.LedCount;
        if (zone.MinLeds != zone.MaxLeds && (!uint.TryParse(LedCount.Text, out count) ||
                count < Math.Max(1u, zone.MinLeds) || count > zone.MaxLeds || count > ushort.MaxValue))
        {
            Status.Text = "Enter the number of LEDs wired to the selected header.";
            return;
        }

        await RunAsync(async () =>
        {
            board = await client.ConfigureZoneAsync(board, zone, count, lifetime.Token);
            var output = new FanOutput(zone.Name, name, count);
            SaveOutputs([.. outputs, output]);
            OutputName.Clear();
            UpdateLists(output.Header);
            Status.Text = $"{name} is mapped to {zone.Name}.";
        });
    }

    private async void ApplyClicked(object sender, RoutedEventArgs e)
    {
        if (OutputList.SelectedItem is not FanOutput output)
            return;

        FanEffect effect = SelectedEffect;
        bool hasColor = RgbColor.TryParse(ColorInput.ColorHex, out RgbColor color);
        if (effect is not (FanEffect.Off or FanEffect.Spectrum) && !hasColor)
        {
            Status.Text = "Pick a color first.";
            return;
        }

        await RunAsync(async () =>
        {
            if (board is null || client is null)
                await ReadHeadersAsync();

            await StopAnimationAsync();
            try
            {
                var update = output with
                {
                    Color = hasColor ? color.Hex : output.Color,
                    SecondColor = SecondColorInput.ColorHex,
                    Brightness = (int)Brightness.Value,
                    Effect = effect,
                    Speed = (int)Speed.Value,
                    Smoothness = (int)Smoothness.Value,
                    HasColor = true
                };
                await ApplyOutputAsync(update);
                SaveOutputs(outputs.Select(item => item.Header == output.Header ? update : item).ToList());
                UpdateLists(update.Header);
                Status.Text = $"Saved and applied {effect} to {update.Name}.";
            }
            finally
            {
                StartAnimation();
            }
        });
    }

    private async Task ApplyOutputAsync(FanOutput output)
    {
        await EnsureOutputAsync(output, lifetime.Token);
        board = await client!.ApplyFanFramesAsync(board!, [output], profile => profile.Render(0), lifetime.Token);
    }

    private async Task EnsureOutputAsync(FanOutput output, CancellationToken token)
    {
        if (client is null || board is null || board.Zones.FirstOrDefault(zone =>
            IsFanHeader(zone) && zone.Name == output.Header) is not { } zone)
            throw new IOException($"{output.Name} is disconnected or its header is unavailable.");

        if (zone.LedCount != output.LedCount)
            board = await client.ConfigureZoneAsync(board, zone, output.LedCount, token);
    }

    private async void RemoveClicked(object sender, RoutedEventArgs e)
    {
        if (OutputList.SelectedItem is not FanOutput output)
            return;

        await RunAsync(async () =>
        {
            await StopAnimationAsync();
            try
            {
                SaveOutputs(outputs.Where(item => item.Header != output.Header).ToList());
                UpdateLists();
                Status.Text = $"Removed the mapping for {output.Name}.";
            }
            finally
            {
                StartAnimation();
            }
        });
    }

    private void StartAnimation()
    {
        if (client is null || board is null || lifetime.IsCancellationRequested)
            return;

        FanOutput[] effects = outputs.Where(output => output.HasColor && output.IsAnimated &&
            board.Zones.Any(zone => zone.Name == output.Header && zone.LedCount == output.LedCount)).ToArray();
        if (effects.Length == 0)
            return;

        animation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        OpenRgbClient connected = client;
        RgbController target = board;
        CancellationToken token = animation.Token;
        animationFrames = Task.Run(() => connected.RunFanAnimationAsync(target, effects,
            (output, seconds) => output.Render(seconds), null, token));
        activeAnimation = ObserveAnimationAsync(animationFrames, token);
    }

    private async Task ObserveAnimationAsync(Task frames, CancellationToken token)
    {
        try
        {
            await frames;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException)
        {
            if (!lifetime.IsCancellationRequested)
                Status.Text = ex is OperationCanceledException ? "The fan effect timed out. Apply it again to resume." : ex.Message;
        }
    }

    private async Task StopAnimationAsync()
    {
        animation?.Cancel();
        if (activeAnimation is not null)
            await activeAnimation;
        animation?.Dispose();
        animation = null;
        activeAnimation = null;
        animationFrames = null;
    }

    private void SaveOutputs(List<FanOutput> next)
    {
        settings.SaveFanOutputs(next);
        outputs = next;
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (IsUpdating || lifetime.IsCancellationRequested)
            return;
        busy = true;
        UpdateControls();
        try { await action(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or SocketException or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            if (!lifetime.IsCancellationRequested)
                Status.Text = ex is OperationCanceledException ? "The lighting engine timed out." : ex.Message;
        }
        finally
        {
            busy = false;
            UpdateControls();
        }
    }

    internal async Task RunSharedAsync(Func<LightingSyncFrame> readFrame, bool blackout,
        TaskCompletionSource ready, CancellationToken token)
    {
        if (IsUpdating)
            throw new IOException("Wait for the current fan lighting change to finish.");

        sharedControl = true;
        UpdateControls();
        using var session = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, token);
        CancellationToken request = session.Token;
        FanOutput[] mapped = outputs.ToArray();
        var previous = new Dictionary<string, uint[]>(StringComparer.Ordinal);
        try
        {
            await StopAnimationAsync();
            request.ThrowIfCancellationRequested();
            await ReadHeadersAsync();
            foreach (FanOutput output in mapped)
                await EnsureOutputAsync(output, request);

            RgbController target = board ?? throw new IOException("No supported fan controller was found.");
            OpenRgbClient connected = client!;
            foreach (FanOutput output in mapped)
            {
                RgbZone zone = target.Zones.Single(item => item.Name == output.Header);
                int offset = OpenRgbClient.LedOffset(target, zone.Index);
                if (target.LedColors.Length - offset < zone.LedCount)
                    throw new IOException($"{output.Name} did not report all of its LED colors.");
                previous.Add(output.Header, target.LedColors.AsSpan(offset, checked((int)zone.LedCount)).ToArray());
            }

            Status.Text = blackout ? "Turning off mapped fan lighting…" : "Starting shared fan lighting…";
            if (blackout)
            {
                sharedFrames = Task.Run(() => connected.BlackoutFansAsync(target, mapped, request));
                await sharedFrames;
                Status.Text = "Fan lighting is blacked out.";
                ready.TrySetResult();
                await Task.Delay(Timeout.Infinite, request);
            }
            else
            {
                sharedFrames = Task.Run(() => connected.RunFanAnimationAsync(target, mapped,
                    (output, _) => readFrame().Render(output), ready, request));
                await Task.WhenAny(ready.Task, sharedFrames);
                if (ready.Task.IsCompletedSuccessfully)
                    Status.Text = "Fans are following lighting sync at 100% brightness.";
                await sharedFrames;
            }
        }
        finally
        {
            try
            {
                if (!lifetime.IsCancellationRequested && sharedFrames is not null && client is { } connected && board is { } target)
                {
                    board = await connected.ApplyFanFramesAsync(target, mapped, output => previous[output.Header], lifetime.Token);
                    Status.Text = "Previous fan lighting restored.";
                }
            }
            finally
            {
                sharedFrames = null;
                sharedControl = false;
                UpdateControls();
                StartAnimation();
            }
        }
    }

    internal Task CloseAsync(bool blackout)
    {
        lifetime.Cancel();
        FanOutput[] mapped = outputs.ToArray();
        if (!blackout || client is not { } connected || board is not { } target || mapped.Length == 0)
            return Task.CompletedTask;

        Task? frames = sharedFrames ?? animationFrames;
        return Task.Run(async () =>
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromMilliseconds(1400));
            try
            {
                if (frames is not null)
                {
                    try { await frames.WaitAsync(deadline.Token); }
                    catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException) { }
                }
                await connected.BlackoutFansAsync(target, mapped, deadline.Token);
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException)
            {
                System.Diagnostics.Trace.TraceWarning($"Could not turn off fan lighting: {ex.Message}");
            }
        });
    }
}
