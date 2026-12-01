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
        return (int)Math.Round(ceiling * Math.Pow(Math.Min(1, peak / 220), 1.35));
    }

    public static RgbColor AtFullBrightness(RgbColor color)
    {
        int highest = Math.Max(color.Red, Math.Max(color.Green, color.Blue));
        if (highest == 0)
            return color;

        byte Scale(byte channel) => (byte)((channel * 255 + highest / 2) / highest);
        return new RgbColor(Scale(color.Red), Scale(color.Green), Scale(color.Blue));
    }
}
