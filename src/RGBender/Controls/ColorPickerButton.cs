using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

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
        if (!RgbColor.TryParse(ColorHex, out RgbColor selected))
            RgbColor.TryParse((string)ColorHexProperty.DefaultMetadata.DefaultValue, out selected);

        var picker = new ColorPickerDialog(selected, Window.GetWindow(this));
        if (picker.ShowDialog() == true)
            SetCurrentValue(ColorHexProperty, picker.SelectedColor.Hex);
    }

    private void UpdateSwatch()
    {
        if (RgbColor.TryParse(ColorHex, out RgbColor color))
            swatch.Background = new SolidColorBrush(Color.FromRgb(color.Red, color.Green, color.Blue));
    }
}
