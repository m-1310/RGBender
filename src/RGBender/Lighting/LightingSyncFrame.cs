namespace RGBender;

internal sealed record LightingSyncFrame(RgbColor Left, RgbColor Right)
{
    public static LightingSyncFrame Solid(RgbColor color) => new(color, color);

    public uint[] Render(FanOutput output)
    {
        int count = checked((int)output.LedCount);
        var colors = new uint[count];
        for (int i = 0; i < count; i++)
        {
            RgbColor color = EffectColors.Blend(Left, Right, count == 1 ? 0.5 : (double)i / (count - 1));
            colors[i] = OpenRgbClient.Pack(AtFullBrightness(color));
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
