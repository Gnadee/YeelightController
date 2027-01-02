using System.Windows.Input;
using System.Windows.Interop;
using YeelightClient.Yeelight;

namespace YeelightClient.Settings;

/// <summary>Registers the shortcuts from the settings with Windows, so that they work in every program.</summary>
internal sealed class HotkeyService : IDisposable
{
    private const int BrightnessStep = 10;
    private const int MessageOnlyParent = -3;

    private readonly SettingsStore _store;
    private readonly BulbManager _manager;
    private readonly HwndSource _window;
    private readonly Dictionary<int, Action> _actions = [];
    private readonly HashSet<string> _unavailable = [];

    public HotkeyService(SettingsStore store, BulbManager manager)
    {
        _store = store;
        _manager = manager;
        _window = new HwndSource(new HwndSourceParameters("YeelightClient hotkeys") { ParentWindow = MessageOnlyParent });
        _window.AddHook(OnWindowMessage);
    }

    /// <summary>Whether Windows refused this shortcut, usually because another program uses it.</summary>
    public bool IsUnavailable(string shortcut) => _unavailable.Contains(shortcut);

    /// <summary>Applies the current settings, replacing what was registered before.</summary>
    public void Register()
    {
        Unregister();
        _unavailable.Clear();

        var settings = _store.Current;
        Add(settings.Hotkeys.GetValueOrDefault(HotkeyAction.ToggleAll), repeat: false, () => _ = _manager.ToggleAllAsync());
        Add(settings.Hotkeys.GetValueOrDefault(HotkeyAction.BrightnessUp), repeat: true, () => _manager.ChangeBrightness(BrightnessStep));
        Add(settings.Hotkeys.GetValueOrDefault(HotkeyAction.BrightnessDown), repeat: true, () => _manager.ChangeBrightness(-BrightnessStep));
        foreach (var preset in settings.Presets)
            Add(preset.Hotkey, repeat: false, () => _ = _manager.ApplyAsync(preset));
    }

    /// <summary>Releases all shortcuts, for example while the user types a new one.</summary>
    public void Unregister()
    {
        foreach (int id in _actions.Keys)
            Native.UnregisterHotKey(_window.Handle, id);
        _actions.Clear();
    }

    private void Add(string? text, bool repeat, Action action)
    {
        if (!Shortcut.TryParse(text, out var shortcut) || !shortcut.IsSafe)
            return;

        // WPF's modifier values are the ones Windows uses.
        uint modifiers = (uint)shortcut.Modifiers | (repeat ? 0 : Native.MOD_NOREPEAT);
        int id = _actions.Count + 1;
        if (Native.RegisterHotKey(_window.Handle, id, modifiers, (uint)KeyInterop.VirtualKeyFromKey(shortcut.Key)))
        {
            _actions.Add(id, action);
        }
        else
        {
            _unavailable.Add(text!);
            Log.Write($"Windows did not accept the shortcut {text}.");
        }
    }

    private nint OnWindowMessage(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == Native.WM_HOTKEY && _actions.TryGetValue((int)wParam, out var action))
        {
            _ = _manager.RunWhenOnlineAsync(action);
            handled = true;
        }
        return 0;
    }

    public void Dispose()
    {
        Unregister();
        _window.Dispose();
    }
}
