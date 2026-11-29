using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Forms = System.Windows.Forms;

namespace RGBender;

public sealed class ColorPickerButton : Button
{
    public static readonly DependencyProperty ColorHexProperty = DependencyProperty.Register(
        nameof(ColorHex), typeof(string), typeof(ColorPickerButton),
        new PropertyMetadata("#BFADFF", (sender, _) => ((ColorPickerButton)sender).UpdateSwatch()));

    private readonly Border swatch = new() { Width = 18, Height = 18, CornerRadius = new CornerRadius(4),
        Margin = new Thickness(0, 0, 8, 0), BorderThickness = new Thickness(1) };

    public string ColorHex { get => (string)GetValue(ColorHexProperty); set => SetValue(ColorHexProperty, value); }

    public ColorPickerButton()
    {
        swatch.SetResourceReference(Border.BorderBrushProperty, "Stroke");
        var label = new StackPanel { Orientation = Orientation.Horizontal };
        label.Children.Add(swatch);
        label.Children.Add(new TextBlock { Text = "Pick color…", VerticalAlignment = VerticalAlignment.Center });
        Content = label;
        UpdateSwatch();
    }

    protected override void OnClick()
    {
        base.OnClick();
        using var picker = new Forms.ColorDialog { FullOpen = true, AnyColor = true };
        if (RgbColor.TryParse(ColorHex, out RgbColor selected))
            picker.Color = System.Drawing.Color.FromArgb(selected.Red, selected.Green, selected.Blue);

        Window? window = Window.GetWindow(this);
        var owner = new NativeOwner(window is null ? IntPtr.Zero : new WindowInteropHelper(window).Handle);
        if (picker.ShowDialog(owner) == Forms.DialogResult.OK)
            ColorHex = new RgbColor(picker.Color.R, picker.Color.G, picker.Color.B).Hex;
    }

    private void UpdateSwatch()
    {
        if (RgbColor.TryParse(ColorHex, out RgbColor color))
            swatch.Background = new SolidColorBrush(Color.FromRgb(color.Red, color.Green, color.Blue));
    }

    private sealed record NativeOwner(IntPtr Handle) : Forms.IWin32Window;
}
