using System.Windows;
using System.Windows.Media;

namespace RGBender;

internal enum AppTheme { Dark, Light }

internal sealed record AppPreferences(AppTheme Theme = AppTheme.Dark, bool KeepInTray = true,
    bool FanBlackout = true, int SelectedTab = 0, bool ResumeScreenSync = false, bool FanLedsOffDuringSync = false);

internal static class Appearance
{
    public static void Apply(ResourceDictionary resources, AppTheme theme)
    {
        bool light = theme == AppTheme.Light;
        Set("Canvas", "#101018", "#F0EFF6");
        Set("Chrome", "#15151F", "#FAF8FD");
        Set("Text", "#F8F5FF", "#201A31");
        Set("Panel", "#191925", "#FFFFFF");
        Set("Field", "#12121D", "#F7F5FB");
        Set("Stroke", "#363448", "#D5CEEA");
        Set("Muted", "#B8B4CC", "#57516B");
        Set("Accent", "#BDA8FF", "#6841BD");
        Set("AccentText", "#1A1028", "#FFFFFF");
        Set("AccentOutline", "#D7C8FF", "#6841BD");
        Set("Control", "#262538", "#EDE8F8");
        Set("ControlStroke", "#454258", "#CCC1E2");
        Set("ControlHoverOverlay", "#14FFFFFF", "#126841BD");
        Set("ControlPressOverlay", "#33000000", "#226841BD");
        Set("Hover", "#302B41", "#E3DAF6");
        Set("Selection", "#43365F", "#E4D8FC");
        Set("SelectedStroke", "#8268AA", "#8467BE");
        Set("Rail", "#535065", "#BDB0D8");
        Set("KnobHover", "#DDCFFF", "#513197");
        Set("LeftMarker", "#FFAB59", "#CA6019");
        Set("RightMarker", "#73BAFF", "#1B6FBD");

        void Set(string name, string dark, string pale)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(light ? pale : dark));
            brush.Freeze();
            resources[name] = brush;
        }
    }
}
