using System.Globalization;
using System.Text;

namespace YeelightClient.Yeelight;

internal enum LightMode { White, Color }

/// <summary>What a bulb is showing. Immutable, so a known-good state can be kept and restored.</summary>
internal sealed record BulbState
{
    public const int MinTemperature = 1700;
    public const int MaxTemperature = 6500;

    public bool Power { get; init; }
    public int Brightness { get; init; } = 100;
    public LightMode Mode { get; init; }
    public int Temperature { get; init; } = 4000;
    public int Hue { get; init; }
    public int Saturation { get; init; } = 100;

    /// <summary>Approximate colour of the light on screen, without its brightness.</summary>
    public int Rgb => Mode == LightMode.Color
        ? LightColor.FromHueSaturation(Hue, Saturation)
        : LightColor.FromTemperature(Temperature);

    /// <summary>Applies the property names and string values used by the bulb. Unknown or invalid ones are ignored.</summary>
    public BulbState With(IReadOnlyDictionary<string, string> properties)
    {
        var state = this;

        if (properties.TryGetValue("power", out var power) && power is "on" or "off")
            state = state with { Power = power == "on" };
        if (TryInt("bright", out int brightness))
            state = state with { Brightness = Math.Clamp(brightness, 1, 100) };
        if (TryInt("ct", out int temperature) && temperature > 0)
            state = state with { Temperature = Math.Clamp(temperature, MinTemperature, MaxTemperature) };

        TryInt("color_mode", out int mode);

        // Hue and saturation are only valid in HSV mode, and rgb only in RGB mode.
        if (mode == 1 && TryInt("rgb", out int rgb))
        {
            var (hue, saturation) = LightColor.ToHueSaturation(rgb);
            state = state with { Hue = hue, Saturation = saturation };
        }
        else
        {
            if (TryInt("hue", out int hue))
                state = state with { Hue = Math.Clamp(hue, 0, 359) };
            if (TryInt("sat", out int saturation))
                state = state with { Saturation = Math.Clamp(saturation, 0, 100) };
        }

        if (mode is 1 or 3)
            state = state with { Mode = LightMode.Color };
        else if (mode == 2)
            state = state with { Mode = LightMode.White };

        return state;

        bool TryInt(string name, out int value)
        {
            value = 0;
            return properties.TryGetValue(name, out var text)
                && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        }
    }
}

internal static class BulbName
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, throwOnInvalidBytes: true);

    /// <summary>
    /// Names with non-ASCII letters are stored on the bulb as Base64. Plain names can look like Base64 too,
    /// so decode only when the result is valid text that really contains non-ASCII letters.
    /// </summary>
    public static string Decode(string raw)
    {
        raw = raw.Trim();
        var buffer = new byte[raw.Length];
        if (raw.Length == 0 || !Convert.TryFromBase64String(raw, buffer, out int length))
            return raw;

        try
        {
            string decoded = StrictUtf8.GetString(buffer, 0, length);
            return decoded.Any(c => c > 127) && !decoded.Any(char.IsControl) ? decoded.Trim() : raw;
        }
        catch (DecoderFallbackException)
        {
            return raw;
        }
    }
}
