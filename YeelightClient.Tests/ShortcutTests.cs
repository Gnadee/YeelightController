using System.Globalization;
using System.Windows.Input;
using YeelightClient.Settings;

namespace YeelightClient.Tests;

public class ShortcutTests
{
    [Theory]
    [InlineData("Ctrl+Alt+L", ModifierKeys.Control | ModifierKeys.Alt, Key.L)]
    [InlineData("Ctrl+Shift+1", ModifierKeys.Control | ModifierKeys.Shift, Key.D1)]
    [InlineData("Win+F5", ModifierKeys.Windows, Key.F5)]
    [InlineData("Ctrl+OemPlus", ModifierKeys.Control, Key.OemPlus)]
    [InlineData("F9", ModifierKeys.None, Key.F9)]
    public void Reads_what_it_writes(string text, ModifierKeys modifiers, Key key)
    {
        Assert.True(Shortcut.TryParse(text, out var shortcut));
        Assert.Equal(new Shortcut(modifiers, key), shortcut);
        Assert.Equal(text, shortcut.ToString());
        Assert.True(shortcut.IsSafe);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Ctrl+")]
    [InlineData("Ctrl+LeftCtrl")]
    [InlineData("Hyper+L")]
    [InlineData("Ctrl+99")]
    [InlineData("Ctrl+Nonsense")]
    public void Ignores_nonsense(string? text) => Assert.False(Shortcut.TryParse(text, out _));

    [Theory]
    [InlineData("L")]
    [InlineData("Shift+L")]
    public void Plain_typing_is_not_a_shortcut(string text)
    {
        Assert.True(Shortcut.TryParse(text, out var shortcut));
        Assert.False(shortcut.IsSafe);
    }

    [Fact]
    public void Works_with_Turkish_letters_rules()
    {
        // In Turkish, "Shift".ToUpper() is "SHİFT" and "win" does not match "WIN".
        var before = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("tr-TR");
        try
        {
            Assert.True(Shortcut.TryParse("shift+win+i", out var shortcut));
            Assert.Equal(new Shortcut(ModifierKeys.Shift | ModifierKeys.Windows, Key.I), shortcut);
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }
}
