using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using YeelightClient.Settings;
using YeelightClient.Yeelight;
using Forms = System.Windows.Forms;

namespace YeelightClient.Tray;

/// <summary>
/// The panel above the taskbar. It is created once and then only shown and hidden, so it opens without delay.
/// </summary>
internal sealed partial class FlyoutWindow : Window
{
    private const double Gap = 12;

    private readonly BulbManager _manager;
    private readonly nint _handle;
    private bool _exiting;

    // The screen corner the panel is attached to, in physical pixels. It grows away from that corner.
    private (int X, int Y, bool Right, bool Bottom)? _corner;

    public FlyoutWindow(BulbManager manager)
    {
        _manager = manager;
        InitializeComponent();
        DataContext = manager;

        _handle = new WindowInteropHelper(this).EnsureHandle();
        HwndSource.FromHwnd(_handle)!.AddHook(OnWindowMessage);
        Native.HideFromTaskSwitcher(_handle);
        Native.RoundCorners(_handle);

        manager.Bulbs.CollectionChanged += (_, _) => UpdateParts();
        manager.BulbChanged += OnBulbChanged;
        UpdateParts();
        WarmUp();
    }

    public event Action? SettingsRequested;

    /// <summary>When the panel was last hidden, as <see cref="Environment.TickCount64"/>.</summary>
    public long HiddenAt { get; private set; }

    private Bulb? Expanded => _manager.Bulbs.FirstOrDefault(b => b.IsExpanded);

    /// <summary>Opens on the monitor that contains the mouse pointer.</summary>
    public void Open()
    {
        long started = Stopwatch.GetTimestamp();

        if (_manager.Bulbs.Count == 1)
            _manager.Bulbs[0].IsExpanded = true;

        MoveToScreen(Forms.Screen.FromPoint(Forms.Cursor.Position));
        Animate();
        Show();
        Activate();
        Native.SetForegroundWindow(_handle);

        Dispatcher.InvokeAsync(
            () => Log.Detail($"Flyout opened in {Stopwatch.GetElapsedTime(started).TotalMilliseconds:0} ms"),
            DispatcherPriority.Loaded);

        _manager.RetryOffline();
        _ = _manager.SearchAsync();
    }

    /// <summary>Lets the window really close.</summary>
    public void CloseForExit()
    {
        _exiting = true;
        Close();
    }

    protected override void OnDeactivated(EventArgs e)
    {
        base.OnDeactivated(e);

        // Not right now: hiding in the middle of a focus change makes Windows give the focus to yet another window.
        Dispatcher.InvokeAsync(() =>
        {
            if (!IsActive)
                Dismiss();
        });
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape)
            Dismiss();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (!_exiting)
        {
            e.Cancel = true; // Alt+F4 hides it like everything else.
            Dismiss();
        }
    }

    public void Dismiss()
    {
        if (!IsVisible || _exiting)
            return;
        HiddenAt = Environment.TickCount64;
        Hide();
    }

    /// <summary>Shows the window once where nobody sees it, so that the first real opening is as quick as the others.</summary>
    private void WarmUp()
    {
        ShowActivated = false;
        Left = Top = -32000;
        Show();
        UpdateLayout();
        Hide();
        ShowActivated = true;
    }

    private void Animate()
    {
        if (!SystemParameters.ClientAreaAnimation)
            return;

        var duration = TimeSpan.FromMilliseconds(140);
        Slide.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty,
            new DoubleAnimation(_corner is { Bottom: false } ? -24 : 24, 0, duration) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        Root.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration));
    }

    private void MoveToScreen(Forms.Screen screen)
    {
        var area = screen.WorkingArea;
        bool right = area.Left <= screen.Bounds.Left; // The taskbar can also be on the left or at the top.
        bool bottom = area.Top <= screen.Bounds.Top;

        // Going there first makes Windows switch the window to that monitor's scaling.
        _corner = null;
        Native.SetWindowPos(_handle, 0, area.Left, area.Top, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        double scale = HwndSource.FromHwnd(_handle)!.CompositionTarget!.TransformToDevice.M11;
        int gap = (int)(Gap * scale);

        MaxHeight = area.Height / scale - 2 * Gap;
        _corner = (right ? area.Right - gap : area.Left + gap, bottom ? area.Bottom - gap : area.Top + gap, right, bottom);
        UpdateLayout();

        Native.GetWindowRect(_handle, out var rect);
        var (x, y) = PositionFor(rect.Right - rect.Left, rect.Bottom - rect.Top);
        Native.SetWindowPos(_handle, 0, x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
    }

    private (int X, int Y) PositionFor(int width, int height)
    {
        var (x, y, right, bottom) = _corner!.Value;
        return (right ? x - width : x, bottom ? y - height : y);
    }

    /// <summary>Moves the window in the same step as it changes size. Doing it afterwards would make it jump.</summary>
    private nint OnWindowMessage(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == Native.WM_WINDOWPOSCHANGING && _corner is not null)
        {
            var position = Marshal.PtrToStructure<Native.WindowPos>(lParam);
            if ((position.Flags & Native.SWP_NOSIZE) == 0)
            {
                (position.X, position.Y) = PositionFor(position.Width, position.Height);
                position.Flags &= ~Native.SWP_NOMOVE;
                Marshal.StructureToPtr(position, lParam, false);
            }
        }
        return 0;
    }

    private void OnBulbChanged(Bulb bulb) => UpdateParts();

    private void UpdateParts()
    {
        int count = _manager.Bulbs.Count;
        AllSwitch.Visibility = count > 1 ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
        PresetArea.Visibility = count == 0 ? Visibility.Collapsed : Visibility.Visible;
        PresetTitle.Text = count > 1 && Expanded is { } bulb ? $"Presets for {bulb.Name}" : count > 1 ? "Presets for all lights" : "Presets";
        SavePreset.IsEnabled = PresetSource is not null;
    }

    /// <summary>The bulb whose light "Save current" stores: the open one, or else the first that is on.</summary>
    private Bulb? PresetSource => Expanded is { } expanded
        ? expanded.CanAdjust ? expanded : null
        : _manager.Bulbs.FirstOrDefault(b => b.CanAdjust);

    private void OnBulbClick(object sender, RoutedEventArgs e)
    {
        var clicked = (Bulb)((FrameworkElement)sender).DataContext;
        bool expand = !clicked.IsExpanded;
        foreach (var bulb in _manager.Bulbs)
            bulb.IsExpanded = bulb == clicked && expand;
        UpdateParts();
    }

    private void OnSearchClick(object sender, RoutedEventArgs e) => _ = _manager.SearchAsync(force: true);

    private void OnPresetClick(object sender, RoutedEventArgs e) =>
        _ = _manager.ApplyAsync((Preset)((FrameworkElement)sender).DataContext, Expanded);

    private void OnSavePresetClick(object sender, RoutedEventArgs e)
    {
        if (PresetSource is { } bulb)
            _manager.AddPreset(bulb.State);
    }

    private void OnSettingsClick(object sender, RoutedEventArgs e)
    {
        Dismiss();
        SettingsRequested?.Invoke();
    }
}
