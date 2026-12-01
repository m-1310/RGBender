namespace RGBender;

internal sealed record LightingSyncFrame(RgbColor Left, RgbColor Right, int Brightness = 100)
{
    public static LightingSyncFrame Solid(RgbColor color, int brightness = 100) => new(color, color, brightness);

    public RgbColor Preview(RgbColor color) => EffectColors.Blend(default, color, Brightness / 100.0);

    public uint[] Render(FanOutput output)
    {
        int count = checked((int)output.LedCount);
        var colors = new uint[count];
        for (int i = 0; i < count; i++)
        {
            RgbColor color = EffectColors.Blend(Left, Right, count == 1 ? 0.5 : (double)i / (count - 1));
            colors[i] = OpenRgbClient.Pack(Preview(AtFullBrightness(color)));
        }
        return colors;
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
