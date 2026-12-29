using System.IO;
using System.Net.NetworkInformation;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using YeelightClient.Settings;
using YeelightClient.Tray;
using YeelightClient.Yeelight;

namespace YeelightClient;

/// <summary>
/// The app lives in the tray and ends only through Exit.
/// For development: --data FOLDER keeps settings and log there, --no-search leaves the network alone, --verbose logs more.
/// </summary>
public partial class App : Application
{
    private Mutex? _singleInstance;
    private EventWaitHandle? _openRequest;
    private SettingsStore? _store;
    private BulbManager? _manager;
    private FlyoutWindow? _flyout;
    private TrayIcon? _tray;
    private HotkeyService? _hotkeys;
    private SettingsWindow? _settings;
    private DispatcherTimer? _networkChanged;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        int data = Array.IndexOf(e.Args, "--data");
        string? folder = data >= 0 && data + 1 < e.Args.Length ? Path.GetFullPath(e.Args[data + 1]) : null;
        if (!ClaimSingleInstance(folder))
        {
            Shutdown();
            return;
        }

        Log.FilePath = Path.Combine(folder ?? FolderIn(Environment.SpecialFolder.LocalApplicationData), "log.txt");
        Log.IsVerbose = e.Args.Contains("--verbose");
        DispatcherUnhandledException += (_, error) =>
        {
            Log.Write($"Unexpected error: {error.Exception}");
            error.Handled = true; // One failed click should not take the tray icon away.
        };
        AppDomain.CurrentDomain.UnhandledException += (_, error) => Log.Write($"Fatal error: {error.ExceptionObject}");
        TaskScheduler.UnobservedTaskException += (_, error) => Log.Write($"Unexpected error in the background: {error.Exception}");

        _store = new SettingsStore(Path.Combine(folder ?? FolderIn(Environment.SpecialFolder.ApplicationData), "settings.json"));
        _manager = new BulbManager(_store, searchNetwork: !e.Args.Contains("--no-search"));
        _flyout = new FlyoutWindow(_manager);
        _tray = new TrayIcon(_manager, _flyout);
        _tray.ExitRequested += () => _ = ExitAsync();
        _tray.SettingsRequested += OpenSettings;
        _flyout.SettingsRequested += OpenSettings;
        _hotkeys = new HotkeyService(_store, _manager);
        _hotkeys.Register();

        ThreadPool.RegisterWaitForSingleObject(_openRequest!, (_, _) => Dispatcher.InvokeAsync(_flyout.Open), null, Timeout.Infinite, false);
        WatchConnection();
        _ = _manager.SearchAsync();
    }

    private static string FolderIn(Environment.SpecialFolder folder) =>
        Path.Combine(Environment.GetFolderPath(folder), "YeelightClient");

    /// <summary>If the app already runs, asks it to open its flyout and returns false.</summary>
    private bool ClaimSingleInstance(string? folder)
    {
        string name = @"Local\YeelightClient" + folder?.Replace('\\', '/');
        _singleInstance = new Mutex(false, name);
        _openRequest = new EventWaitHandle(false, EventResetMode.AutoReset, name + "-open");
        try
        {
            if (_singleInstance.WaitOne(0))
                return true;
        }
        catch (AbandonedMutexException)
        {
            return true; // The last run crashed; the mutex is ours now.
        }

        Native.AllowSetForegroundWindow(Native.ASFW_ANY);
        _openRequest.Set();
        return false;
    }

    private void OpenSettings()
    {
        if (_settings is null)
        {
            _settings = new SettingsWindow(_store!, _manager!, _hotkeys!);
            _settings.Closed += (_, _) => _settings = null;
            _settings.Show();
        }
        if (_settings.WindowState == WindowState.Minimized)
            _settings.WindowState = WindowState.Normal;
        _settings.Activate();
    }

    private void WatchConnection()
    {
        // Network changes come in bursts, so act when they have settled.
        _networkChanged = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _networkChanged.Tick += (_, _) =>
        {
            _networkChanged.Stop();
            _manager!.RetryOffline();
            _ = _manager.SearchAsync(force: true);
        };
        NetworkChange.NetworkAddressChanged += OnNetworkChanged;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
    }

    private void OnNetworkChanged(object? sender, EventArgs e) => Dispatcher.InvokeAsync(() =>
    {
        _networkChanged!.Stop();
        _networkChanged.Start();
    });

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode != PowerModes.Resume)
            return;
        Dispatcher.InvokeAsync(() =>
        {
            _manager!.ReconnectAll();
            OnNetworkChanged(null, EventArgs.Empty);
        });
    }

    private async Task ExitAsync()
    {
        _tray!.Dispose(); // First, so that the icon is gone at once.
        _flyout!.CloseForExit();
        _settings?.Close();
        _hotkeys!.Dispose();
        NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        await _manager!.DisposeAsync();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // Also reached when Windows shuts down.
        _store?.SaveNow();
        _tray?.Dispose();
        base.OnExit(e);
    }
}
