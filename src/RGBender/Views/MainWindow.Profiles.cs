using System.IO;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Threading;

namespace RGBender;

public partial class MainWindow
{
    internal bool CanChangeProfiles => initialized && !closing && !busy && !PcLighting.IsUpdating;

    internal LightingPreset CaptureLightingProfile(string name)
    {
        var state = store.LoadActive();
        SavedLight[] snapshots = lights.Select(light =>
        {
            WizReading? baseline = lightingTask is null ? light.Reading : screenSyncOriginals?.GetValueOrDefault(light);
            return !pendingLights.Contains(light.Settings.Id) && baseline is not null
                ? light.Settings.WithAppearance(baseline) : light.Settings;
        }).ToArray();
        return new LightingPreset(name, state with { Lights = snapshots, Sync = CurrentSyncSettings(), Razer = null });
    }

    internal async Task<string> RestoreLightingProfileAsync(LightingPreset preset)
    {
        if (!CanChangeProfiles)
            return "Wait for the current lighting change to finish.";

        busy = true;
        UpdateControls();
        try
        {
            refreshCancellation?.Cancel();
            lightingCancellation?.Cancel();
            if (lightingTask is { } running)
            {
                try { await running; }
                catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
                await Dispatcher.Yield(DispatcherPriority.Background);
            }
            if (closing)
                return "RGBender is exiting.";

            syncSaveTimer.Stop();
            var addresses = lights.ToDictionary(light => light.Settings.Id, light => light.Settings.Address);
            var state = preset.Lighting with
            {
                Razer = store.LoadActive().Razer,
                Lights = preset.Lighting.Lights.Select(light =>
                    addresses.TryGetValue(light.Id, out string? address) ? light with { Address = address } : light).ToArray()
            };
            store.SaveActive(state);
            LoadLightingControls(state);
            bool fansRestored = await PcLighting.RestoreAsync(state.Fans);

            var pending = new List<string>();
            if (!fansRestored)
                pending.Add("fan lighting");

            busy = false;
            await RefreshAutomaticallyAsync();
            if (pendingLights.Count > 0)
                pending.Add($"{pendingLights.Count} WiZ {(pendingLights.Count == 1 ? "light" : "lights")}");
            return pending.Count == 0 ? $"Restored {preset.Name}." :
                $"Saved {preset.Name} as the active profile. Still pending: {string.Join(", ", pending)}.";
        }
        finally
        {
            busy = false;
            UpdateControls();
        }
    }

    private void LoadLightingControls(LightingState state)
    {
        string? selectedId = SelectedLight?.Settings.Id;
        lights.Clear();
        pendingLights.Clear();
        foreach (SavedLight saved in state.Lights)
        {
            lights.Add(new LightEntry(saved));
            if (saved.HasSavedAppearance)
                pendingLights.Add(saved.Id);
        }
        LightList.SelectedItem = lights.FirstOrDefault(light => light.Settings.Id == selectedId) ?? lights.FirstOrDefault();

        savedSync = state.Sync;
        SyncBrightness.Value = savedSync.Brightness;
        Smoothing.Value = savedSync.Smoothing;
        EdgeWidth.Value = savedSync.EdgeWidth;
        pendingScreenSync = state.ScreenSync;
        UpdateControls();
    }

    private async Task RestorePendingLightsAsync(CancellationToken token)
    {
        LightEntry[] targets = lights.Where(light => light.Reading is not null &&
            pendingLights.Contains(light.Settings.Id)).ToArray();
        await Task.WhenAll(targets.Select(async light =>
        {
            WizReading current = light.Reading!;
            WizReading desired = light.Settings.DesiredAppearance(current);
            try
            {
                await wiz.RestoreAppearanceAsync(light.Settings, current, desired, token);
                token.ThrowIfCancellationRequested();
                light.Update(desired);
                pendingLights.Remove(light.Settings.Id);
                if (ReferenceEquals(SelectedLight, light))
                    LoadSelectedOutput(desired);
            }
            catch (Exception ex) when (ex is IOException or SocketException)
            {
                System.Diagnostics.Trace.TraceInformation($"WiZ restore pending for {light.Name}: {ex.Message}");
            }
        }));
    }
}
