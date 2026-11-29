using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RGBender;

internal sealed record SyncSettings(int Brightness = 45, int Smoothing = 55, int EdgeWidth = 12)
{
    public SyncSettings Validated() => new(Math.Clamp(Brightness, 10, 100),
        Math.Clamp(Smoothing, 0, 90), Math.Clamp(EdgeWidth, 5, 30));
}

internal sealed record LightingState(SavedLight[] Lights, FanOutput[] Fans, RazerProfile? Razer, SyncSettings Sync, bool ScreenSync = false)
{
    public LightingState Validated()
    {
        var occupied = new HashSet<ScreenZone>();
        var lights = (Lights ?? []).Where(light => light is not null &&
            light.Id is not null && WizClient.NormalizeId(light.Id) == light.Id &&
            !string.IsNullOrWhiteSpace(light.Name) && WizClient.TryLocalAddress(light.Address ?? "", out _))
            .DistinctBy(light => light.Id).Select(light => light with
            {
                Zone = Enum.IsDefined(light.Zone) && (light.Zone == ScreenZone.Unassigned || occupied.Add(light.Zone))
                    ? light.Zone : ScreenZone.Unassigned,
                Color = RgbColor.TryParse(light.Color ?? "", out RgbColor parsed) ? parsed.Hex : null,
                Brightness = light.Brightness is { } brightness ? Math.Clamp(brightness, 10, 100) : null
            }).ToArray();

        var fans = (Fans ?? []).Where(item => item is not null && !string.IsNullOrWhiteSpace(item.Header) &&
            !string.IsNullOrWhiteSpace(item.Name) && item.LedCount is > 0 and <= ushort.MaxValue)
            .DistinctBy(item => item.Header, StringComparer.OrdinalIgnoreCase).Select(item => item.Validated()).ToArray();

        return new(lights, fans, Razer?.Validated(), (Sync ?? new()).Validated(), ScreenSync);
    }
}

internal sealed record LightingPreset(string Name, LightingState Lighting);

internal sealed class SettingsStore
{
    private const string ActiveFile = "lighting-state.json";
    private const string PresetsFile = "lighting-profiles.json";
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    internal static string DirectoryPath { get; } = Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.ApplicationData), "RGBender");

    public LightingState LoadActive() => (Read<LightingState>(ActiveFile) ??
        new LightingState(Read<SavedLight[]>("lights.json") ?? [], Read<FanOutput[]>("fan-outputs.json") ?? [],
            Read<RazerProfile>("razer.json"), Read<SyncSettings>("sync.json") ?? new(), LoadPreferences().ResumeScreenSync)).Validated();

    public void SaveActive(LightingState state) => Write(ActiveFile, state.Validated());

    public IReadOnlyList<LightingPreset> LoadPresets() => (Read<LightingPreset[]>(PresetsFile) ?? [])
        .Where(profile => profile is not null && !string.IsNullOrWhiteSpace(profile.Name) && profile.Lighting is not null)
        .Select(profile => profile with { Lighting = profile.Lighting.Validated() })
        .DistinctBy(profile => profile.Name, StringComparer.OrdinalIgnoreCase)
        .OrderBy(profile => profile.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();

    public void SavePreset(LightingPreset preset)
    {
        var profiles = LoadPresets();
        LightingPreset? previous = profiles.FirstOrDefault(item => StringComparer.OrdinalIgnoreCase.Equals(item.Name, preset.Name));
        var remaining = profiles.Where(item => item != previous);
        var saved = preset with { Lighting = preset.Lighting with { Razer = previous?.Lighting.Razer } };
        Write(PresetsFile, remaining.Append(saved));
    }

    public void RemovePreset(string name) => Write(PresetsFile,
        LoadPresets().Where(item => !StringComparer.OrdinalIgnoreCase.Equals(item.Name, name)));

    public void SaveLights(IEnumerable<SavedLight> lights) => SaveActive(LoadActive() with { Lights = lights.ToArray() });
    public void SaveFanOutputs(IEnumerable<FanOutput> outputs) => SaveActive(LoadActive() with { Fans = outputs.ToArray() });
    public void SaveRazer(RazerProfile profile) => SaveActive(LoadActive() with { Razer = profile });
    public void ForgetRazer() => SaveActive(LoadActive() with { Razer = null });
    public void SaveScreenSync(bool resume) => SaveActive(LoadActive() with { ScreenSync = resume });
    public void SaveSync(SyncSettings settings) => SaveActive(LoadActive() with { Sync = settings });

    public AppPreferences LoadPreferences() => Read<AppPreferences>("preferences.json") ?? new();
    public void SavePreferences(AppPreferences settings) => Write("preferences.json", settings);

    private T? Read<T>(string name)
    {
        string path = Path.Combine(DirectoryPath, name);
        return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), JsonOptions) : default;
    }

    private void Write<T>(string name, T value)
    {
        Directory.CreateDirectory(DirectoryPath);
        string path = Path.Combine(DirectoryPath, name);
        string temporaryPath = path + ".tmp";
        try
        {
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(value, JsonOptions));
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }
}
