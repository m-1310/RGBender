using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace RGBender;

public partial class ColorPickerDialog : Window
{
    private readonly SolidColorBrush hueBrush = new();
    private readonly SolidColorBrush selectionBrush = new();
    private double saturation;
    private double brightness;
    private bool updating = true;

    internal RgbColor SelectedColor { get; private set; }

    internal ColorPickerDialog(RgbColor initial, Window? owner)
    {
        InitializeComponent();
        if (owner is not null)
            Owner = owner;
        else
            WindowStartupLocation = WindowStartupLocation.CenterScreen;

        ColorPlane.Background = hueBrush;
        HueSlider.Foreground = hueBrush;
        SelectedSwatch.Background = selectionBrush;
        PreviousSwatch.Background = new SolidColorBrush(ToMediaColor(initial));
        SetFromRgb(initial);
        UpdateSelection(updateHex: true);
        updating = false;
        Loaded += (_, _) => ColorPlane.Focus();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (Application.Current is App app)
            WindowFrame.Apply(this, app.Preferences.Theme);
    }

    private void ChooseClicked(object sender, RoutedEventArgs e) => DialogResult = true;

    private void HexChanged(object sender, TextChangedEventArgs e)
    {
        if (updating)
            return;

        bool valid = RgbColor.TryParse(HexInput.Text, out RgbColor color);
        ChooseButton.IsEnabled = valid;
        HexHint.Text = valid ? "" : "Enter six hex digits, such as #BDA8FF.";
        if (!valid)
            return;

        updating = true;
        SetFromRgb(color);
        UpdateSelection(updateHex: false);
        updating = false;
    }

    private void HueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) => UpdateFromControls();

    private void PlaneSizeChanged(object sender, SizeChangedEventArgs e) => PositionMarker();

    private void ColorPlaneDown(object sender, MouseButtonEventArgs e)
    {
        ColorPlane.Focus();
        ColorPlane.CaptureMouse();
        SetPlanePoint(e.GetPosition(ColorPlane));
        e.Handled = true;
    }

    private void ColorPlaneMove(object sender, MouseEventArgs e)
    {
        if (ColorPlane.IsMouseCaptured && e.LeftButton == MouseButtonState.Pressed)
            SetPlanePoint(e.GetPosition(ColorPlane));
    }

    private void ColorPlaneUp(object sender, MouseButtonEventArgs e)
    {
        if (!ColorPlane.IsMouseCaptured)
            return;

        SetPlanePoint(e.GetPosition(ColorPlane));
        ColorPlane.ReleaseMouseCapture();
        e.Handled = true;
    }

    private void ColorPlaneKeyDown(object sender, KeyEventArgs e)
    {
        double step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 0.1 : 0.01;
        switch (e.Key)
        {
            case Key.Left: saturation -= step; break;
            case Key.Right: saturation += step; break;
            case Key.Up: brightness += step; break;
            case Key.Down: brightness -= step; break;
            default: return;
        }

        saturation = Math.Clamp(saturation, 0, 1);
        brightness = Math.Clamp(brightness, 0, 1);
        UpdateFromControls();
        e.Handled = true;
    }

    private void SetPlanePoint(Point point)
    {
        if (ColorPlane.ActualWidth <= 0 || ColorPlane.ActualHeight <= 0)
            return;

        saturation = Math.Clamp(point.X / ColorPlane.ActualWidth, 0, 1);
        brightness = 1 - Math.Clamp(point.Y / ColorPlane.ActualHeight, 0, 1);
        UpdateFromControls();
    }

    private void UpdateFromControls()
    {
        if (updating)
            return;

        updating = true;
        UpdateSelection(updateHex: true);
        updating = false;
    }

    private void UpdateSelection(bool updateHex)
    {
        double hue = HueSlider.Value;
        hueBrush.Color = ToMediaColor(FromHsv(hue, 1, 1));
        SelectedColor = FromHsv(hue, saturation, brightness);
        selectionBrush.Color = ToMediaColor(SelectedColor);
        PositionMarker();
        if (updateHex)
        {
            HexInput.Text = SelectedColor.Hex;
            ChooseButton.IsEnabled = true;
            HexHint.Text = "";
        }
    }

    private void PositionMarker()
    {
        if (ColorMarker is null)
            return;

        double left = saturation * ColorPlane.ActualWidth - ColorMarker.Width / 2;
        double top = (1 - brightness) * ColorPlane.ActualHeight - ColorMarker.Height / 2;
        Canvas.SetLeft(ColorMarker, Math.Clamp(left, 0, Math.Max(0, ColorPlane.ActualWidth - ColorMarker.Width)));
        Canvas.SetTop(ColorMarker, Math.Clamp(top, 0, Math.Max(0, ColorPlane.ActualHeight - ColorMarker.Height)));
    }

    private void SetFromRgb(RgbColor color)
    {
        double red = color.Red / 255.0;
        double green = color.Green / 255.0;
        double blue = color.Blue / 255.0;
        brightness = Math.Max(red, Math.Max(green, blue));
        double delta = brightness - Math.Min(red, Math.Min(green, blue));
        saturation = brightness == 0 ? 0 : delta / brightness;
        if (delta == 0)
            return;

        double segment = brightness == red ? (green - blue) / delta :
            brightness == green ? (blue - red) / delta + 2 : (red - green) / delta + 4;
        HueSlider.Value = (segment * 60 + 360) % 360;
    }

    private static RgbColor FromHsv(double hue, double saturation, double brightness)
    {
        double segment = (hue % 360) / 60;
        double chroma = saturation * brightness;
        double offset = chroma * (1 - Math.Abs(segment % 2 - 1));
        double floor = brightness - chroma;
        (double red, double green, double blue) = (int)segment switch
        {
            0 => (chroma, offset, 0d),
            1 => (offset, chroma, 0d),
            2 => (0d, chroma, offset),
            3 => (0d, offset, chroma),
            4 => (offset, 0d, chroma),
            _ => (chroma, 0d, offset)
        };
        return new RgbColor(Channel(red), Channel(green), Channel(blue));

        byte Channel(double value) => (byte)Math.Round((value + floor) * 255);
    }

    private static Color ToMediaColor(RgbColor color) => Color.FromRgb(color.Red, color.Green, color.Blue);
}

public sealed class ColorPlaneSurface : Border
{
    protected override AutomationPeer OnCreateAutomationPeer() => new ColorPlanePeer(this);

    private sealed class ColorPlanePeer(ColorPlaneSurface owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override string GetClassNameCore() => nameof(ColorPlaneSurface);
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Pane;
    }
}
