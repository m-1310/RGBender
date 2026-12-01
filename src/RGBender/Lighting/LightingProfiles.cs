namespace RGBender;

internal enum LinkedEffect { Static, Breathing, Spectrum, Pulse, ColorFade, Off }

internal sealed record RazerProfile(LinkedEffect Effect = LinkedEffect.Static, string Color = "#BFADFF",
    int Brightness = 70, int Speed = 50, string SecondColor = "#71C9FF", int Smoothness = 80)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsAnimated => Effect is not (LinkedEffect.Static or LinkedEffect.Off);

    public RazerProfile Validated() => this with
    {
        Effect = Enum.IsDefined(Effect) ? Effect : LinkedEffect.Static,
        Color = EffectColors.Validate(Color, "#BFADFF"),
        SecondColor = EffectColors.Validate(SecondColor, "#71C9FF"),
        Brightness = Math.Clamp(Brightness, 0, 100),
        Speed = Math.Clamp(Speed, 5, 100),
        Smoothness = Math.Clamp(Smoothness, 0, 100)
    };

    public RgbColor Frame(double seconds = 0)
    {
        if (Effect == LinkedEffect.Off)
            return default;

        RgbColor.TryParse(Color, out RgbColor color);
        double cycle = seconds * (0.10 + Speed * 0.009);
        double phase = cycle - Math.Floor(cycle);
        double level = Brightness / 100.0;
        if (Effect == LinkedEffect.Breathing)
            level *= 0.12 + 0.88 * EffectColors.Fade(phase, Smoothness);
        if (Effect == LinkedEffect.Pulse)
            level *= EffectColors.Pulse(phase, Smoothness);
        if (Effect == LinkedEffect.ColorFade)
        {
            RgbColor.TryParse(SecondColor, out RgbColor second);
            color = EffectColors.Blend(color, second, EffectColors.Fade(phase, Smoothness));
        }
        if (Effect == LinkedEffect.Spectrum)
            return EffectColors.Spectrum(phase, level, Smoothness);
        return EffectColors.Blend(default, color, level);
    }
}

internal enum FanEffect { Static, Breathing, Pulse, Spectrum, Wave, Off, ColorFade, Chase }

internal sealed record FanOutput(string Header, string Name, uint LedCount, string Color = "#BFADFF",
    int Brightness = 70, bool HasColor = false, FanEffect Effect = FanEffect.Static, int Speed = 50,
    string SecondColor = "#71C9FF", int Smoothness = 80)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string Details => $"{Header} · {LedCount} {(LedCount == 1 ? "LED" : "LEDs")}";
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsAnimated => Effect is not (FanEffect.Static or FanEffect.Off);
    public override string ToString() => Name;

    public FanOutput Validated() => this with
    {
        Color = EffectColors.Validate(Color, "#BFADFF"),
        SecondColor = EffectColors.Validate(SecondColor, "#71C9FF"),
        Brightness = Math.Clamp(Brightness, 0, 100),
        Effect = Enum.IsDefined(Effect) ? Effect : FanEffect.Static,
        Speed = Math.Clamp(Speed, 5, 100),
        Smoothness = Math.Clamp(Smoothness, 0, 100)
    };

    internal static double CycleSeconds(int speed)
    {
        const double slowestCycle = 120;
        const double fastestCycle = 8;
        double sliderPosition = (Math.Clamp(speed, 5, 100) - 5) / 95.0;
        return slowestCycle * Math.Pow(fastestCycle / slowestCycle, sliderPosition);
    }

    public uint[] Render(double seconds)
    {
        int count = checked((int)LedCount);
        if (Effect == FanEffect.Off)
            return new uint[count];

        double level = Brightness / 100.0;
        double cycles = seconds / CycleSeconds(Speed);
        double phase = cycles - Math.Floor(cycles);
        if (Effect == FanEffect.Spectrum)
            return Enumerable.Repeat(OpenRgbClient.Pack(EffectColors.Spectrum(phase, level, Smoothness)), count).ToArray();

        RgbColor.TryParse(Color, out RgbColor color);
        RgbColor.TryParse(SecondColor, out RgbColor second);
        if (Effect == FanEffect.Breathing)
            level *= 0.12 + 0.88 * EffectColors.Fade(phase, Smoothness);
        else if (Effect == FanEffect.Pulse)
        {
            double beatStrength = phase < 0.5 ? 1 : 0.72;
            level *= 0.10 + 0.9 * beatStrength * EffectColors.Fade(phase * 2, Smoothness);
        }
        else if (Effect == FanEffect.ColorFade)
            color = EffectColors.Blend(color, second, EffectColors.Fade(phase, Smoothness));

        if (Effect == FanEffect.Chase)
        {
            return Enumerable.Range(0, count).Select(led =>
            {
                double position = phase - led / (double)count;
                position -= Math.Floor(position + 0.5);
                double distance = position < 0 ? -position / 0.10 : position / 0.25;
                double tail = EffectColors.Ease(Math.Max(0, 1 - distance), Smoothness);
                return PackScaled(EffectColors.Blend(second, color, tail), level * (0.18 + 0.82 * tail));
            }).ToArray();
        }

        if (Effect != FanEffect.Wave)
            return Enumerable.Repeat(PackScaled(color, level), count).ToArray();

        return Enumerable.Range(0, count).Select(led =>
        {
            double wave = EffectColors.Fade(phase - led / (double)count, Smoothness);
            return PackScaled(EffectColors.Blend(second, color, wave), level * (0.4 + 0.6 * wave));
        }).ToArray();
    }

    private static uint PackScaled(RgbColor color, double level) => OpenRgbClient.Pack(EffectColors.Blend(default, color, level));
}

internal static class EffectColors
{
    public static string Validate(string? color, string fallback) =>
        RgbColor.TryParse(color ?? "", out RgbColor parsed) ? parsed.Hex : fallback;

    public static double Ease(double value, double smoothness) =>
        value + (value * value * (3 - 2 * value) - value) * (smoothness / 100.0);

    public static double Fade(double phase, int smoothness)
    {
        double cycle = phase - Math.Floor(phase);
        return Ease(1 - Math.Abs(2 * cycle - 1), smoothness);
    }

    public static double Pulse(double phase, int smoothness)
    {
        double first = Math.Max(0, 1 - Math.Abs(phase - 0.13) / 0.12);
        double second = Math.Max(0, 0.75 - Math.Abs(phase - 0.36) / 0.11);
        return 0.10 + 0.9 * Ease(Math.Max(first, second), smoothness);
    }

    public static RgbColor Spectrum(double phase, double level, int smoothness)
    {
        double hue = phase * 6;
        double ramp = EffectColors.Ease(hue - Math.Floor(hue), smoothness * 0.35);
        double x = (int)hue % 2 == 0 ? ramp : 1 - ramp;
        (double r, double g, double b) = (int)hue switch
        {
            0 => (1.0, x, 0.0),
            1 => (x, 1.0, 0.0),
            2 => (0.0, 1.0, x),
            3 => (0.0, x, 1.0),
            4 => (x, 0.0, 1.0),
            _ => (1.0, 0.0, x)
        };
        return new RgbColor((byte)Math.Round(255 * r * level), (byte)Math.Round(255 * g * level),
            (byte)Math.Round(255 * b * level));
    }

    public static RgbColor Blend(RgbColor first, RgbColor second, double amount)
    {
        byte Mix(byte from, byte to) => (byte)Math.Round(from + (to - from) * amount);
        return new RgbColor(Mix(first.Red, second.Red), Mix(first.Green, second.Green), Mix(first.Blue, second.Blue));
    }
}
