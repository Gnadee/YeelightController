using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Threading;
using YeelightClient.Yeelight;
using Forms = System.Windows.Forms;

namespace YeelightClient.Tray;

/// <summary>Owns the icon in the notification area. Dispose it on exit, or Windows leaves a dead icon behind.</summary>
internal sealed class TrayIcon : IDisposable
{
    private readonly BulbManager _manager;
    private readonly FlyoutWindow _flyout;
    private readonly Forms.NotifyIcon _icon;

    // One menu that is refilled each time. A new one per click would pile up graphics objects.
    private readonly ContextMenu _menu = new() { Placement = PlacementMode.MousePoint };

    // Invisible. Takes the focus before the menu opens, because a focus change afterwards would close the menu.
    private readonly HwndSource _menuOwner = new(new HwndSourceParameters("YeelightClient tray", 0, 0) { WindowStyle = Native.WS_POPUP });

    private bool _wasOpen;

    public TrayIcon(BulbManager manager, FlyoutWindow flyout)
    {
        _manager = manager;
        _flyout = flyout;

        using var stream = Application.GetResourceStream(new Uri("pack://application:,,,/icon.ico")).Stream;
        _icon = new Forms.NotifyIcon
        {
            Icon = new System.Drawing.Icon(stream, Forms.SystemInformation.SmallIconSize),
            Text = "Yeelight",
            Visible = true,
        };
        _icon.MouseDown += OnMouseDown;
        _icon.MouseUp += OnMouseUp;
    }

    public event Action? SettingsRequested;

    public event Action? ExitRequested;

    private void OnMouseDown(object? sender, Forms.MouseEventArgs e)
    {
        // Pressing the icon takes the focus from the flyout, which hides it. Without this check, releasing would open it again.
        _wasOpen = _flyout.IsVisible || Environment.TickCount64 - _flyout.HiddenAt < 200;
    }

    private void OnMouseUp(object? sender, Forms.MouseEventArgs e)
    {
        if (e.Button == Forms.MouseButtons.Left)
        {
            if (_wasOpen)
                _flyout.Dismiss();
            else
                _flyout.Open();
            _wasOpen = false;
        }
        else if (e.Button == Forms.MouseButtons.Right)
        {
            // Without the focus, clicking elsewhere would not close the menu.
            Native.SetForegroundWindow(_menuOwner.Handle);
            _flyout.Dismiss();
            _flyout.Dispatcher.InvokeAsync(ShowMenu, DispatcherPriority.Background); // When the focus has settled.
        }
    }

    private void ShowMenu()
    {
        _menu.IsOpen = false; // Clicked again while open: move it to the pointer.
        _menu.Items.Clear();
        bool anyOnline = _manager.Bulbs.Any(b => b.IsOnline);

        Add(_menu, "All on", () => _ = _manager.SetAllAsync(true), anyOnline);
        Add(_menu, "All off", () => _ = _manager.SetAllAsync(false), anyOnline);

        if (_manager.Presets.Count > 0)
        {
            var presets = Add(_menu, "Presets", null, anyOnline);
            foreach (var preset in _manager.Presets)
                Add(presets, preset.Name, () => _ = _manager.ApplyAsync(preset));
        }

        _menu.Items.Add(new Separator());
        Add(_menu, "Settings", () => SettingsRequested?.Invoke());
        Add(_menu, "Exit", () => ExitRequested?.Invoke());

        _menu.IsOpen = true;
    }

    private static MenuItem Add(ItemsControl parent, string text, Action? action, bool enabled = true)
    {
        // As a TextBlock, because a plain header would turn underscores in preset names into shortcuts.
        var item = new MenuItem { Header = new TextBlock { Text = text }, IsEnabled = enabled };
        if (action is not null)
            item.Click += (_, _) => action();
        parent.Items.Add(item);
        return item;
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Icon?.Dispose();
        _icon.Dispose();
        _menuOwner.Dispose();
    }
}
