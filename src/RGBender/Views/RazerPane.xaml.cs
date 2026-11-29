using System.IO;
using System.Net.Sockets;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace RGBender;

public partial class RazerPane : UserControl
{
    private sealed record DeviceRow(string Name, string Type);
    private readonly SettingsStore settings = new();
    private readonly CancellationTokenSource lifetime = new();
    private CancellationTokenSource? animation;
    private Task? active;
    private RazerProfile? saved;
    private bool refreshed;
    private bool changing;

    public RazerPane()
    {
        InitializeComponent();
        StopButton.IsEnabled = false;
        UpdateEffectControls();
    }

    private static LightingEngine Engine => ((App)Application.Current).Engine;

    internal bool IsUpdating => changing;

    internal async Task<bool> RestoreAsync(RazerProfile? profile)
    {
        if (profile is null)
        {
            await StopEffectAsync();
            saved = null;
            StopButton.IsEnabled = false;
            Status.Text = "No Razer effect is saved in this profile.";
            return true;
        }

        foreach (RadioButton button in EffectButtons.Children.OfType<RadioButton>())
            button.IsChecked = Equals(button.Tag, profile.Effect.ToString());
        ColorInput.ColorHex = profile.Color;
        SecondColorInput.ColorHex = profile.SecondColor;
        Brightness.Value = profile.Brightness;
        Speed.Value = profile.Speed;
        Smoothness.Value = profile.Smoothness;
        UpdateEffectControls();
        return await StartAsync(profile, save: false);
    }

    internal async Task ActivateAsync()
    {
        if (!refreshed)
            await RefreshAsync();
    }

    private async void RefreshClicked(object sender, RoutedEventArgs e) => await RefreshAsync();

    private async Task RefreshAsync()
    {
        RefreshButton.IsEnabled = false;
        try
        {
            OpenRgbClient client = await Engine.ConnectAsync(lifetime.Token);
            await ReadDevicesAsync(client);
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            if (!lifetime.IsCancellationRequested)
                Status.Text = ex.Message;
        }
        finally
        {
            RefreshButton.IsEnabled = !lifetime.IsCancellationRequested;
        }
    }

    private async Task ReadDevicesAsync(OpenRgbClient client)
    {
        var detected = (await client.DiscoverAsync(lifetime.Token)).Where(OpenRgbClient.IsRazerPeripheral)
            .Select(device => new DeviceRow(device.Name, device.Keyboard ? "Keyboard" : "Mouse")).ToArray();
        Devices.ItemsSource = detected;
        EmptyState.Text = "No compatible keyboard or mouse detected.";
        EmptyState.Visibility = detected.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        refreshed = true;
    }

    private LinkedEffect SelectedEffect => EffectButtons?.Children.OfType<RadioButton>()
        .FirstOrDefault(button => button.IsChecked == true)?.Tag is string name && Enum.TryParse(name, out LinkedEffect effect)
        ? effect : LinkedEffect.Static;

    private void ModeChanged(object sender, RoutedEventArgs e) => UpdateEffectControls();

    private void UpdateEffectControls()
    {
        if (Speed is null || Smoothness is null || AlternateColor is null)
            return;

        LinkedEffect effect = SelectedEffect;
        Speed.IsEnabled = effect is not (LinkedEffect.Static or LinkedEffect.Off);
        Smoothness.IsEnabled = Speed.IsEnabled;
        Brightness.IsEnabled = effect != LinkedEffect.Off;
        ColorOptions.IsEnabled = effect is not (LinkedEffect.Spectrum or LinkedEffect.Off);
        AlternateColor.Visibility = effect == LinkedEffect.ColorFade ? Visibility.Visible : Visibility.Collapsed;
    }

    private void PresetClicked(object sender, RoutedEventArgs e) => ColorInput.ColorHex = (string)((Button)sender).Tag;

    private async void ApplyClicked(object sender, RoutedEventArgs e)
    {
        var profile = new RazerProfile(SelectedEffect, ColorInput.ColorHex, (int)Brightness.Value,
            (int)Speed.Value, SecondColorInput.ColorHex, (int)Smoothness.Value);
        await StartAsync(profile.Validated(), save: true);
    }

    private async Task<bool> StartAsync(RazerProfile profile, bool save)
    {
        if (changing || lifetime.IsCancellationRequested)
            return false;

        changing = true;
        ApplyButton.IsEnabled = false;
        try
        {
            await StopEffectAsync();
            if (save)
                settings.SaveRazer(profile);
            saved = profile;
            StopButton.IsEnabled = saved is not null;
            Status.Text = "Connecting to Razer devices…";
            OpenRgbClient client = await Engine.ConnectAsync(lifetime.Token);
            await ReadDevicesAsync(client);
            var next = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            animation = next;
            var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            active = RunEffectAsync(client, profile, ready, next.Token);
            return await ready.Task;
        }
        catch (Exception ex) when (ex is IOException or SocketException or UnauthorizedAccessException or JsonException or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            if (!lifetime.IsCancellationRequested)
                Status.Text = ex.Message;
            return false;
        }
        finally
        {
            changing = false;
            ApplyButton.IsEnabled = !lifetime.IsCancellationRequested;
        }
    }

    private async Task RunEffectAsync(OpenRgbClient client, RazerProfile profile, TaskCompletionSource<bool> ready,
        CancellationToken token)
    {
        try
        {
            var progress = new Progress<int>(count =>
            {
                ready.TrySetResult(true);
                if (!token.IsCancellationRequested)
                    Status.Text = $"{(profile.Effect == LinkedEffect.ColorFade ? "Color fade" : profile.Effect)} applied to {count} {(count == 1 ? "Razer device" : "linked Razer devices")}.";
            });
            await Task.Run(() => client.RunLinkedAsync(profile, progress, token));
            ready.TrySetResult(true);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException)
        {
            Status.Text = ex is OperationCanceledException ? "Lighting timed out. Refresh the devices and apply again." : ex.Message;
        }
        finally { ready.TrySetResult(false); }
    }

    private async void ClearClicked(object sender, RoutedEventArgs e)
    {
        if (changing)
            return;
        try
        {
            await StopEffectAsync();
            settings.ForgetRazer();
            saved = null;
            StopButton.IsEnabled = false;
            Status.Text = "Saved Razer effect cleared. The devices keep their last color.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Status.Text = ex.Message;
        }
    }

    private async Task StopEffectAsync()
    {
        animation?.Cancel();
        if (active is not null)
            await active;
        animation?.Dispose();
        animation = null;
        active = null;
    }

    internal void Close() => lifetime.Cancel();
}
