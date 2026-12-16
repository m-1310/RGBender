namespace RGBender;

internal sealed record LightingSyncFrame(RgbColor Left, RgbColor Right, RgbColor FanColor, int Brightness)
{
    public static LightingSyncFrame Solid(RgbColor color, int brightness = 100) => new(color, color, color, brightness);

    public RgbColor Preview(RgbColor color) => EffectColors.Blend(default, color, Brightness / 100.0);

    public uint[] Render(FanOutput output) =>
        Enumerable.Repeat(OpenRgbClient.Pack(Preview(FanColor)), checked((int)output.LedCount)).ToArray();

    public static int ScreenBrightness(RgbColor screenColor, int ceiling)
    {
        double peak = Math.Max(screenColor.Red, Math.Max(screenColor.Green, screenColor.Blue));
        if (peak == 0 || ceiling <= 0)
            return 0;

        return (int)Math.Round(ceiling * Math.Pow(Math.Min(1, peak / 160), 0.70));
    }

    public static RgbColor VividScreenColor(RgbColor sample)
    {
        int peak = Math.Max(sample.Red, Math.Max(sample.Green, sample.Blue));
        if (peak == 0)
            return sample;

        int neutral = Math.Min(sample.Red, Math.Min(sample.Green, sample.Blue));
        double saturation = 1 - (double)neutral / peak;
        double strength = Math.Clamp((saturation - 0.10) / 0.55, 0, 1) * Math.Clamp((peak - 45) / 120.0, 0, 1);
        // Subtract a common neutral component so the hue stays in the same RGB direction.
        int reduction = (int)Math.Round(neutral * strength * 0.70);
        return AtFullBrightness(new RgbColor((byte)(sample.Red - reduction), (byte)(sample.Green - reduction),
            (byte)(sample.Blue - reduction)));
    }

    private static RgbColor AtFullBrightness(RgbColor color)
    {
        int highest = Math.Max(color.Red, Math.Max(color.Green, color.Blue));
        if (highest == 0)
            return color;

        byte Scale(byte channel) => (byte)((channel * 255 + highest / 2) / highest);
        return new RgbColor(Scale(color.Red), Scale(color.Green), Scale(color.Blue));
    }
}
