using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using YeelightClient.Settings;

namespace YeelightClient.Controls;

/// <summary>A text box that records the key combination pressed in it. Backspace or Delete clears it.</summary>
internal sealed class ShortcutBox : TextBox
{
    public static readonly DependencyProperty ShortcutTextProperty = DependencyProperty.Register(
        nameof(ShortcutText), typeof(string), typeof(ShortcutBox),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((ShortcutBox)d).ShowText()));

    public ShortcutBox()
    {
        SetResourceReference(StyleProperty, typeof(TextBox));
        IsReadOnly = true;
        IsReadOnlyCaretVisible = false;
        ContextMenu = null;
        Loaded += (_, _) => ShowText();
    }

    public string? ShortcutText
    {
        get => (string?)GetValue(ShortcutTextProperty);
        set => SetValue(ShortcutTextProperty, value);
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnGotKeyboardFocus(e);
        ShowText();
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        ShowText();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var modifiers = Keyboard.Modifiers;

        if (modifiers is ModifierKeys.None or ModifierKeys.Shift && key is Key.Tab or Key.Escape or Key.Enter)
            return; // These keep their usual meaning.

        e.Handled = true;
        if (modifiers == ModifierKeys.None && key is Key.Back or Key.Delete)
            ShortcutText = null;
        else if (!Shortcut.IsModifier(key) && new Shortcut(modifiers, key) is { IsSafe: true } shortcut)
            ShortcutText = shortcut.ToString();
    }

    private void ShowText() => Text = ShortcutText ?? (IsKeyboardFocused ? "Press a combination" : "None");
}
