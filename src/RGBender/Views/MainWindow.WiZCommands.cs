using System.IO;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using System.Windows;

namespace RGBender;

public partial class MainWindow
{
    private static readonly TimeSpan LightCommandTimeout = TimeSpan.FromSeconds(5);
    private CancellationTokenSource? lightCommandCancellation;

    private async void PowerClicked(object sender, RoutedEventArgs e)
    {
        if (SelectedLight is not { } light)
            return;

        if (light.Reading is not { } reading)
        {
            await RunLightCommandAsync(light, "Checking bulb connection…", "is online",
                token => wiz.FindLightAsync(light.Settings, token), saveAppearance: false);
            return;
        }

        bool turnOn = !reading.IsOn;
        await SendAsync(new { state = turnOn }, turnOn ? "Turning on…" : "Turning off…",
            turnOn ? "is on" : "is off", state => state.IsOn == turnOn);
    }

    private async void ApplyClicked(object sender, RoutedEventArgs e)
    {
        if (!RgbColor.TryParse(ColorInput.ColorHex, out RgbColor color))
        {
            SetLightCommandStatus("Pick a color first.");
            return;
        }

        int brightness = (int)Brightness.Value;
        await SendAsync(WizClient.ColorCommand(color, brightness), "Applying color…", "confirmed the new color",
            state => state.IsOn && state.Color == color && state.Brightness == brightness);
    }

    private async void BrightnessClicked(object sender, RoutedEventArgs e)
    {
        int brightness = (int)Brightness.Value;
        await SendAsync(new { dimming = brightness }, "Updating brightness…", "confirmed the new brightness",
            state => state.Brightness == brightness);
    }

    private Task SendAsync(object command, string pending, string outcome, Func<WizReading, bool> matches)
    {
        if (SelectedLight is not { Reading: not null } light)
            return Task.CompletedTask;

        return RunLightCommandAsync(light, pending, outcome,
            token => wiz.SetAndConfirmAsync(light.Settings, command, matches, token), saveAppearance: true);
    }

    private Task RunLightCommandAsync(LightEntry light, string pending, string outcome,
        Func<CancellationToken, Task<WizReading>> execute, bool saveAppearance) => RunDeviceActionAsync(async () =>
    {
        using var cancel = new CancellationTokenSource();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, cancel.Token);
        deadline.CancelAfter(LightCommandTimeout);
        lightCommandCancellation = cancel;
        SetLightCommandStatus(pending);
        UpdateControls();

        WizReading actual;
        try
        {
            // Keep discovery and socket work off the dispatcher, and bound the UI wait.
            actual = await Task.Run(() => execute(deadline.Token), deadline.Token).WaitAsync(deadline.Token);
        }
        catch (WizCommandException ex)
        {
            light.Update(ex.Reading);
            SetLightCommandStatus(ex.Message);
            return;
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            if (!closing)
            {
                light.Update(null);
                SetLightCommandStatus(cancel.IsCancellationRequested
                    ? "Cancelled. Retry connection to check the bulb’s current state."
                    : "The request timed out. Check the bulb’s power and WiZ local communication, then retry.");
            }
            return;
        }
        catch (Exception ex) when (ex is SocketException or NetworkInformationException)
        {
            light.Update(null);
            SetLightCommandStatus("Could not reach this bulb. Check your local network, then retry.");
            System.Diagnostics.Trace.TraceInformation(ex.ToString());
            return;
        }
        finally
        {
            lightCommandCancellation = null;
        }

        if (closing)
            return;

        light.Update(actual);
        if (!saveAppearance)
            LoadSelectedOutput(actual);
        else
            pendingLights.Remove(light.Settings.Id);

        SavedLight next = saveAppearance ? light.Settings.WithAppearance(actual) : light.Settings;
        try
        {
            store.SaveLights(lights.Select(item => ReferenceEquals(item, light) ? next : item.Settings));
            light.Configure(next);
            SetLightCommandStatus($"{light.Name} {outcome}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            SetLightCommandStatus($"{light.Name} {outcome}, but RGBender couldn’t save the settings.");
            System.Diagnostics.Trace.TraceInformation(ex.ToString());
        }
    });

    private void CancelLightCommandClicked(object sender, RoutedEventArgs e)
    {
        lightCommandCancellation?.Cancel();
        SetLightCommandStatus("Cancelling…");
        UpdateControls();
    }

    private void SetLightCommandStatus(string? message)
    {
        LightCommandStatus.Text = message ?? "";
        LightCommandStatus.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;
    }
}
