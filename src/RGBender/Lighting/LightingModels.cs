using System.ComponentModel;
using System.Net;

namespace RGBender;

public enum ScreenZone
{
    Unassigned,
    Left,
    Right
}

internal readonly record struct RgbColor(byte Red, byte Green, byte Blue)
{
    public string Hex => $"#{Red:X2}{Green:X2}{Blue:X2}";

    public static bool TryParse(string text, out RgbColor color)
    {
        string digits = text.Trim();
        if (digits.StartsWith('#'))
            digits = digits[1..];

        if (digits.Length == 6 && uint.TryParse(digits, System.Globalization.NumberStyles.AllowHexSpecifier,
                System.Globalization.CultureInfo.InvariantCulture, out uint value))
        {
            color = new RgbColor((byte)(value >> 16), (byte)(value >> 8), (byte)value);
            return true;
        }

        color = default;
        return false;
    }
}

internal sealed record WizReading(string Id, IPAddress Address, bool IsOn, int Brightness,
    RgbColor? Color, int? Temperature, int? Scene, byte? CoolWhite, byte? WarmWhite);

internal sealed record SavedLight(string Id, string Name, ScreenZone Zone, string Address,
    string? Color = null, int? Brightness = null, bool? IsOn = null, int? Scene = null,
    int? Temperature = null, byte? CoolWhite = null, byte? WarmWhite = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasSavedAppearance => Color is not null || Brightness.HasValue || IsOn.HasValue;

    public SavedLight WithAppearance(WizReading reading) => this with
    {
        Color = reading.Color?.Hex,
        Brightness = reading.Brightness,
        IsOn = reading.IsOn,
        Scene = reading.Scene,
        Temperature = reading.Temperature,
        CoolWhite = reading.CoolWhite,
        WarmWhite = reading.WarmWhite
    };

    public WizReading DesiredAppearance(WizReading before)
    {
        RgbColor? color = RgbColor.TryParse(Color ?? "", out RgbColor parsed) ? parsed : null;
        bool describesMode = Scene.HasValue || color.HasValue || Temperature.HasValue;
        return before with
        {
            IsOn = IsOn ?? before.IsOn,
            Brightness = Brightness ?? before.Brightness,
            Color = describesMode ? color : before.Color,
            Scene = describesMode ? Scene : before.Scene,
            Temperature = describesMode ? Temperature : before.Temperature,
            CoolWhite = describesMode ? CoolWhite : before.CoolWhite,
            WarmWhite = describesMode ? WarmWhite : before.WarmWhite
        };
    }
}

internal sealed class LightEntry(SavedLight settings) : INotifyPropertyChanged
{
    public SavedLight Settings { get; private set; } = settings;
    public WizReading? Reading { get; private set; }
    public string Name => Settings.Name;
    public ScreenZone Zone => Settings.Zone;
    public string Connection => Reading is null ? "Offline" : Reading.IsOn ? "On" : "Off";

    public void Update(WizReading? reading)
    {
        Reading = reading;
        if (reading is not null)
            Settings = Settings with { Address = reading.Address.ToString() };
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }

    public void Configure(SavedLight settings)
    {
        Settings = settings;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
