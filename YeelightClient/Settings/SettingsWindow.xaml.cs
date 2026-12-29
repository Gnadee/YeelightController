using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using YeelightClient.Yeelight;

namespace YeelightClient.Settings;

/// <summary>Names, shortcuts and other settings. Everything applies at once; there is no OK button.</summary>
internal sealed partial class SettingsWindow : Window
{
    private readonly SettingsStore _store;
    private readonly HotkeyService _hotkeys;

    public SettingsWindow(SettingsStore store, BulbManager manager, HotkeyService hotkeys)
    {
        _store = store;
        _hotkeys = hotkeys;
        Manager = manager;
        InitializeComponent();
        DataContext = this;

        // Not the Click event, which is not raised when a screen reader switches the box.
        AutostartBox.IsChecked = Autostart.IsEnabled;
        AutostartBox.Checked += OnAutostartChanged;
        AutostartBox.Unchecked += OnAutostartChanged;

        FillShortcuts();
        manager.Presets.CollectionChanged += OnPresetsChanged;
        Closed += (_, _) =>
        {
            manager.Presets.CollectionChanged -= OnPresetsChanged;
            _hotkeys.Register(); // In case it was closed while a shortcut was being typed.
        };
    }

    public BulbManager Manager { get; }

    public ObservableCollection<ShortcutRow> Shortcuts { get; } = [];

    private void OnPresetsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        FillShortcuts();
        _hotkeys.Register();
        CheckShortcuts();
    }

    private void FillShortcuts()
    {
        NoPresets.Visibility = Manager.Presets.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        Shortcuts.Clear();
        AddAction("All lights on or off", HotkeyAction.ToggleAll);
        AddAction("Brighter", HotkeyAction.BrightnessUp);
        AddAction("Dimmer", HotkeyAction.BrightnessDown);
        foreach (var preset in Manager.Presets)
            Shortcuts.Add(new ShortcutRow(() => $"Preset: {preset.Name}", () => preset.Hotkey, text => preset.Hotkey = text, _store.SaveSoon));
        CheckShortcuts();

        void AddAction(string title, HotkeyAction action) => Shortcuts.Add(new ShortcutRow(
            () => title,
            () => _store.Current.Hotkeys.GetValueOrDefault(action),
            text =>
            {
                if (text is null)
                    _store.Current.Hotkeys.Remove(action);
                else
                    _store.Current.Hotkeys[action] = text;
            },
            _store.SaveSoon));
    }

    private void CheckShortcuts()
    {
        foreach (var row in Shortcuts)
        {
            row.Problem = row.Shortcut is not { } shortcut ? null
                : Shortcuts.Count(r => r.Shortcut == shortcut) > 1 ? "Used more than once here."
                : _hotkeys.IsUnavailable(shortcut) ? "Another program already uses this combination."
                : null;
        }
    }

    // While a shortcut is typed, none may be active, or pressing a current one would trigger it.
    private void OnShortcutFocus(object sender, KeyboardFocusChangedEventArgs e) => _hotkeys.Unregister();

    private void OnShortcutFocusLost(object sender, KeyboardFocusChangedEventArgs e)
    {
        _hotkeys.Register();
        CheckShortcuts();
    }

    private void OnAddBulbClick(object sender, RoutedEventArgs e)
    {
        bool valid = SsdpResponse.TryParseEndPoint(AddressBox.Text, out var endPoint);
        AddressProblem.Visibility = valid ? Visibility.Collapsed : Visibility.Visible;
        if (valid)
        {
            Manager.AddByAddress(endPoint!);
            AddressBox.Clear();
        }
    }

    private void OnAddressKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
            OnAddBulbClick(sender, e);
    }

    private void OnSearchClick(object sender, RoutedEventArgs e) => _ = Manager.SearchAsync(force: true);

    private void OnRemoveBulbClick(object sender, RoutedEventArgs e) =>
        _ = Manager.RemoveAsync((Bulb)((FrameworkElement)sender).DataContext);

    private void OnDeletePresetClick(object sender, RoutedEventArgs e)
    {
        Manager.Presets.Remove((Preset)((FrameworkElement)sender).DataContext);
        _store.SaveSoon();
    }

    private void OnPresetNameChanged(object sender, RoutedEventArgs e)
    {
        if (!((FrameworkElement)sender).IsKeyboardFocusWithin)
            return; // Only filled in, not typed.
        _store.SaveSoon();
        foreach (var row in Shortcuts)
            row.RefreshTitle();
    }

    private void OnAutostartChanged(object sender, RoutedEventArgs e)
    {
        try
        {
            if (AutostartBox.IsChecked != Autostart.IsEnabled)
                Autostart.Set(AutostartBox.IsChecked == true);
        }
        catch (Exception error) when (error is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            Log.Write($"Could not change the start with Windows: {error.Message}");
        }
        AutostartBox.IsChecked = Autostart.IsEnabled;
    }
}

/// <summary>One line in the list of shortcuts.</summary>
internal sealed class ShortcutRow(Func<string> title, Func<string?> get, Action<string?> set, Action save) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public string Title => title();

    public string? Shortcut
    {
        get => get();
        set
        {
            set(value);
            save();
            Problem = null;
        }
    }

    public string? Problem
    {
        get;
        set
        {
            field = value;
            PropertyChanged?.Invoke(this, new(nameof(Problem)));
        }
    }

    public void RefreshTitle() => PropertyChanged?.Invoke(this, new(nameof(Title)));
}
