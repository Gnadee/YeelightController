using System.ComponentModel;
using System.Net;
using System.Runtime.CompilerServices;

namespace YeelightClient.Yeelight;

/// <summary>
/// One bulb as shown to the user. Changes show at once and are undone if the bulb does not accept them.
/// Belongs to the thread that created it (the UI thread).
/// </summary>
internal sealed class Bulb : INotifyPropertyChanged, IAsyncDisposable
{
    /// <summary>Time between commands while a slider moves. The bulb fades for just as long, so the light never stops in between.</summary>
    private static readonly TimeSpan SliderInterval = TimeSpan.FromMilliseconds(400);

    private readonly record struct Change(Func<BulbState, BulbState> Apply, string Method, object[] Parameters);

    private readonly SynchronizationContext _context;
    private readonly BulbConnection _connection;
    private readonly LatestValueSender<Change> _brightnessSender;
    private readonly LatestValueSender<Change> _colorSender;
    private BulbState _confirmed = new();
    private BulbState _shown = new();
    private int _powerPending;

    public Bulb(string id, BulbConnection connection)
    {
        _context = SynchronizationContext.Current ?? throw new InvalidOperationException("Create bulbs on the UI thread.");
        Id = id;
        _connection = connection;
        _connection.PropertiesReceived += properties => _context.Post(_ => ApplyFromBulb(properties), null);
        _connection.OnlineChanged += _ => _context.Post(_ => OnOnlineChanged(), null);
        _brightnessSender = new(SliderInterval, () => _connection.HasSpareQuota, SendAsync);
        _colorSender = new(SliderInterval, () => _connection.HasSpareQuota, SendAsync);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Id { get; set; }

    public IPEndPoint EndPoint => _connection.EndPoint;

    public string Address => EndPoint.Port == SsdpResponse.DefaultPort ? EndPoint.Address.ToString() : EndPoint.ToString();

    public string Model { get; private set; } = "";

    public IReadOnlySet<string> Support { get; private set; } = new HashSet<string>();

    /// <summary>The name stored on the bulb by the phone app.</summary>
    public string BulbOwnName { get; private set; } = "";

    /// <summary>The name given in this app. Empty to use the bulb's own.</summary>
    public string CustomName
    {
        get;
        set
        {
            field = value; // Not trimmed here, or a space could not be typed.
            Notify();
            Notify(nameof(Name));
        }
    } = "";

    public string Name =>
        CustomName.Trim() is { Length: > 0 } custom ? custom : DefaultName;

    /// <summary>What the bulb is called without a name from this app.</summary>
    public string DefaultName =>
        BulbOwnName.Length > 0 ? BulbOwnName
        : IsStrip ? $"Light strip {Address}"
        : $"Bulb {Address}";

    public bool IsStrip => Model.StartsWith("strip", StringComparison.Ordinal);

    public bool IsOnline => _connection.IsOnline;

    public BulbState State => _shown;

    public bool SupportsColor { get; private set; }

    public bool SupportsWhite { get; private set; }

    public bool SupportsBoth => SupportsColor && SupportsWhite;

    /// <summary>Controls other than the switch work only while the light is on.</summary>
    public bool CanAdjust => IsOnline && IsOn;

    public bool IsOn
    {
        get => _shown.Power;
        set
        {
            if (value != _shown.Power)
                _ = SetPowerAsync(value, FadeTime);
        }
    }

    public int Brightness
    {
        get => _shown.Brightness;
        set
        {
            value = Math.Clamp(value, 1, 100);
            if (value != _shown.Brightness)
                _ = Submit(_brightnessSender, new(s => s with { Brightness = value }, "set_bright", Smooth(value)));
        }
    }

    public int Temperature
    {
        get => _shown.Temperature;
        set
        {
            value = Math.Clamp(value, BulbState.MinTemperature, BulbState.MaxTemperature);
            if (value != _shown.Temperature || _shown.Mode != LightMode.White)
                _ = Submit(_colorSender, new(s => s with { Temperature = value, Mode = LightMode.White }, "set_ct_abx", Smooth(value)));
        }
    }

    public int Hue
    {
        get => _shown.Hue;
        set
        {
            if (value != _shown.Hue || _shown.Mode != LightMode.Color)
                SetColor(value, _shown.Saturation);
        }
    }

    public int Saturation
    {
        get => _shown.Saturation;
        set
        {
            if (value != _shown.Saturation || _shown.Mode != LightMode.Color)
                SetColor(_shown.Hue, value);
        }
    }

    /// <summary>How long switching on or off takes.</summary>
    public TimeSpan FadeTime { get; set; } = TimeSpan.FromMilliseconds(300);

    public string? Error
    {
        get;
        private set
        {
            field = value;
            Notify();
        }
    }

    /// <summary>Whether the row in the flyout shows its sliders.</summary>
    public bool IsExpanded
    {
        get;
        set
        {
            field = value;
            Notify();
        }
    }

    /// <summary>Which of the two slider sets is visible. Follows the bulb, but can be switched without changing the light.</summary>
    public bool ShowsColor
    {
        get => SupportsColor && (field || !SupportsWhite);
        set
        {
            field = value;
            Notify();
            Notify(nameof(ShowsWhite));
        }
    }

    public bool ShowsWhite => SupportsWhite && !ShowsColor;

    public string StatusText => !IsOnline ? "Offline" : IsOn ? $"{Brightness}%" : "Off";

    public int LightRgb => _shown.Rgb;

    /// <summary>The chosen hue at full intensity.</summary>
    public int PureColorRgb => LightColor.FromHueSaturation(Hue, 100);

    public void Start() => _connection.Start();

    public void Reconnect() => _connection.Reconnect();

    public void RetryNow() => _connection.RetryNow();

    public Task SetPowerAsync(bool on, TimeSpan fade)
    {
        int ms = (int)fade.TotalMilliseconds;
        string power = on ? "on" : "off";
        object[] parameters = ms < 30 ? [power, "sudden", 0] : [power, "smooth", ms]; // 30 ms is the shortest fade.
        return SendPowerAsync(new(s => s with { Power = on }, "set_power", parameters));
    }

    /// <summary>Switches on with the given light, as far as this bulb supports it.</summary>
    public Task ApplyAsync(BulbState light)
    {
        bool color = light.Mode == LightMode.Color;
        if (color && SupportsColor)
            return SendPowerAsync(new(
                s => s with { Power = true, Brightness = light.Brightness, Mode = LightMode.Color, Hue = light.Hue, Saturation = light.Saturation },
                "set_scene",
                UsesHsv
                    ? ["hsv", light.Hue, light.Saturation, light.Brightness]
                    : ["color", LightColor.FromHueSaturation(light.Hue, light.Saturation), light.Brightness]));

        if (SupportsWhite)
        {
            int temperature = color ? _shown.Temperature : light.Temperature;
            return SendPowerAsync(new(
                s => s with { Power = true, Brightness = light.Brightness, Mode = LightMode.White, Temperature = temperature },
                "set_scene", ["ct", temperature, light.Brightness]));
        }

        return SwitchOnThenDimAsync();

        async Task SwitchOnThenDimAsync()
        {
            await SetPowerAsync(true, FadeTime);
            if (IsOn)
                Brightness = light.Brightness;
        }
    }

    /// <summary>Takes over what the bulb said about itself in a search or what was remembered from last time.</summary>
    public void Describe(string model, string ownName, IReadOnlySet<string> support)
    {
        Model = model;
        BulbOwnName = ownName;
        Support = support;
        SupportsColor = support.Contains("set_hsv") || support.Contains("set_rgb");
        SupportsWhite = support.Contains("set_ct_abx");
        NotifyAll();
    }

    public void MoveTo(IPEndPoint endPoint)
    {
        _connection.MoveTo(endPoint);
        NotifyAll();
    }

    private void SetColor(int hue, int saturation)
    {
        hue = Math.Clamp(hue, 0, 359);
        saturation = Math.Clamp(saturation, 0, 100);
        _ = Submit(_colorSender, new(
            s => s with { Hue = hue, Saturation = saturation, Mode = LightMode.Color },
            UsesHsv ? "set_hsv" : "set_rgb",
            UsesHsv ? Smooth(hue, saturation) : Smooth(LightColor.FromHueSaturation(hue, saturation))));
    }

    private bool UsesHsv => Support.Count == 0 || Support.Contains("set_hsv");

    private static object[] Smooth(params object[] values) => [.. values, "smooth", (int)SliderInterval.TotalMilliseconds];

    private async Task Submit(LatestValueSender<Change> sender, Change change)
    {
        Show(change.Apply(_shown));
        await sender.SubmitAsync(change);
        ShowConfirmed();
    }

    private async Task SendPowerAsync(Change change)
    {
        _powerPending++;
        Show(change.Apply(_shown));
        await SendAsync(change);
        _powerPending--;
        ShowConfirmed();
    }

    private async Task SendAsync(Change change)
    {
        try
        {
            await _connection.SendAsync(change.Method, change.Parameters);
            _confirmed = change.Apply(_confirmed);
            if (Error is not null)
                Error = null;
        }
        catch (BulbException e)
        {
            Error = e.Message;
        }
    }

    private void ApplyFromBulb(IReadOnlyDictionary<string, string> properties)
    {
        _confirmed = _confirmed.With(properties);

        // Bulbs added by address never described themselves, but they leave out values they do not have.
        if (Support.Count == 0)
        {
            SupportsWhite |= properties.ContainsKey("ct");
            SupportsColor |= properties.ContainsKey("rgb") || properties.ContainsKey("hue");
        }

        if (properties.TryGetValue("name", out var name))
            BulbOwnName = BulbName.Decode(name);

        ShowConfirmed();
    }

    private void OnOnlineChanged()
    {
        if (IsOnline)
            Error = null;
        NotifyAll();
    }

    /// <summary>Shows what the bulb reported, except for values the user is changing right now.</summary>
    private void ShowConfirmed()
    {
        var state = _confirmed;
        if (_powerPending > 0)
            state = _shown;
        if (_brightnessSender.IsBusy)
            state = state with { Brightness = _shown.Brightness };
        if (_colorSender.IsBusy)
            state = state with { Mode = _shown.Mode, Temperature = _shown.Temperature, Hue = _shown.Hue, Saturation = _shown.Saturation };
        Show(state);
    }

    private void Show(BulbState state)
    {
        bool modeChanged = state.Mode != _shown.Mode;
        _shown = state;
        if (modeChanged)
            ShowsColor = state.Mode == LightMode.Color;
        NotifyAll();
    }

    private void Notify([CallerMemberName] string? property = null) => PropertyChanged?.Invoke(this, new(property));

    private void NotifyAll() => Notify("");

    public ValueTask DisposeAsync() => _connection.DisposeAsync();
}
