using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace RGBender;

internal static class WindowFrame
{
    private const int UseImmersiveDarkMode = 20;
    private const int CaptionColor = 35;
    private const int TextColor = 36;

    public static void Apply(Window window, AppTheme theme)
    {
        nint handle = new WindowInteropHelper(window).Handle;
        if (handle == 0)
            return;

        Set(handle, UseImmersiveDarkMode, theme == AppTheme.Dark ? 1 : 0);
        if (window.TryFindResource("Chrome") is SolidColorBrush caption)
            Set(handle, CaptionColor, ColorRef(caption.Color));
        if (window.TryFindResource("Text") is SolidColorBrush text)
            Set(handle, TextColor, ColorRef(text.Color));
    }

    private static int ColorRef(Color color) => color.R | color.G << 8 | color.B << 16;

    private static void Set(nint handle, int attribute, int value) =>
        DwmSetWindowAttribute(handle, attribute, in value, sizeof(int));

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, in int value, int size);
}
