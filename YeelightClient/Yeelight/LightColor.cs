namespace YeelightClient.Yeelight;

/// <summary>Colour conversions. RGB values are packed as 0xRRGGBB, as the bulb expects.</summary>
internal static class LightColor
{
    public static (int Hue, int Saturation) ToHueSaturation(int rgb)
    {
        double r = (rgb >> 16 & 0xFF) / 255.0, g = (rgb >> 8 & 0xFF) / 255.0, b = (rgb & 0xFF) / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), range = max - Math.Min(r, Math.Min(g, b));
        if (range == 0)
            return (0, 0);

        double hue = max == r ? (g - b) / range : max == g ? 2 + (b - r) / range : 4 + (r - g) / range;
        return (((int)Math.Round(hue * 60) + 360) % 360, (int)Math.Round(range / max * 100));
    }

    public static int FromHueSaturation(int hue, int saturation)
    {
        double s = saturation / 100.0;
        return Channel(5) << 16 | Channel(3) << 8 | Channel(1);

        int Channel(int offset)
        {
            double k = (offset + hue / 60.0) % 6;
            return (int)Math.Round((1 - s * Math.Clamp(Math.Min(k, 4 - k), 0, 1)) * 255);
        }
    }

    /// <summary>Approximate screen colour of a white light, for display only.</summary>
    public static int FromTemperature(int kelvin)
    {
        double t = kelvin / 100.0;
        double g = 99.4708025861 * Math.Log(t) - 161.1195681661;
        double b = t <= 19 ? 0 : 138.5177312231 * Math.Log(t - 10) - 305.0447927307;
        return 0xFF0000 | Byte(g) << 8 | Byte(b);

        static int Byte(double value) => (int)Math.Clamp(Math.Round(value), 0, 255);
    }
}
