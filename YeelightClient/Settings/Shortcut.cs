using System.Diagnostics.CodeAnalysis;
using System.Windows.Input;

namespace YeelightClient.Settings;

/// <summary>A key combination such as "Ctrl+Alt+L", the form in which it is shown and saved.</summary>
internal sealed record Shortcut(ModifierKeys Modifiers, Key Key)
{
    /// <summary>
    /// Whether it may be used in every program. A plain letter, or Shift with one, would make normal typing impossible.
    /// </summary>
    public bool IsSafe => (Modifiers & ~ModifierKeys.Shift) != 0 || Key is >= Key.F1 and <= Key.F24;

    public static bool IsModifier(Key key) => key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
        or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin;

    public override string ToString()
    {
        var parts = new List<string>();
        if (Modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (Modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (Modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (Modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        parts.Add(Key is >= Key.D0 and <= Key.D9 ? ((char)('0' + (Key - Key.D0))).ToString() : Key.ToString());
        return string.Join('+', parts);
    }

    public static bool TryParse(string? text, [NotNullWhen(true)] out Shortcut? shortcut)
    {
        shortcut = null;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        string[] parts = text.Split('+', StringSplitOptions.TrimEntries);
        var modifiers = ModifierKeys.None;
        foreach (string part in parts[..^1])
        {
            switch (part.ToUpperInvariant())
            {
                case "CTRL": modifiers |= ModifierKeys.Control; break;
                case "ALT": modifiers |= ModifierKeys.Alt; break;
                case "SHIFT": modifiers |= ModifierKeys.Shift; break;
                case "WIN": modifiers |= ModifierKeys.Windows; break;
                default: return false;
            }
        }

        string name = parts[^1];
        if (name.Length == 1 && char.IsAsciiDigit(name[0]))
            name = "D" + name;
        if (name.Length == 0 || !char.IsAsciiLetter(name[0]) || !Enum.TryParse(name, ignoreCase: true, out Key key) || key == Key.None || IsModifier(key))
            return false;

        shortcut = new(modifiers, key);
        return true;
    }
}
