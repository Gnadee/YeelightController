using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text.Json.Serialization;
using YeelightClient.Yeelight;

namespace YeelightClient.Settings;

/// <summary>Everything that is remembered between runs. Stored as JSON by <see cref="SettingsStore"/>.</summary>
internal sealed class AppSettings
{
    public int FadeMilliseconds { get; set; } = 300;
    public List<KnownBulb> Bulbs { get; set; } = [];
    public ObservableCollection<Preset> Presets { get; set; } = [];

    /// <summary>Shortcuts such as "Ctrl+Alt+L" by action. Actions without one are left out.</summary>
    public Dictionary<HotkeyAction, string> Hotkeys { get; set; } = [];
}

internal enum HotkeyAction { ToggleAll, BrightnessUp, BrightnessDown }

/// <summary>Enough about a bulb to show it and connect to it before a search has finished.</summary>
internal sealed record KnownBulb(string Id, string Address, string Model, string OwnName, string CustomName, string[] Support);

internal sealed class Preset : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public required string Name
    {
        get;
        set
        {
            field = value;
            PropertyChanged?.Invoke(this, new(nameof(Name)));
        }
    }

    public required LightMode Mode { get; init; }
    public required int Brightness { get; init; }
    public int Temperature { get; init; } = 4000;
    public int Hue { get; init; }
    public int Saturation { get; init; }

    /// <summary>Optional shortcut that applies this preset to all bulbs.</summary>
    public string? Hotkey { get; set; }

    [JsonIgnore]
    public BulbState Light => new()
    {
        Power = true,
        Mode = Mode,
        Brightness = Math.Clamp(Brightness, 1, 100),
        Temperature = Math.Clamp(Temperature, BulbState.MinTemperature, BulbState.MaxTemperature),
        Hue = Math.Clamp(Hue, 0, 359),
        Saturation = Math.Clamp(Saturation, 0, 100),
    };

    /// <summary>Screen colour for the dot next to the name.</summary>
    [JsonIgnore]
    public int LightRgb => Light.Rgb;

    public static Preset From(BulbState state) => new()
    {
        Name = Describe(state),
        Mode = state.Mode,
        Brightness = state.Brightness,
        Temperature = state.Temperature,
        Hue = state.Hue,
        Saturation = state.Saturation,
    };

    /// <summary>A starting name such as "Warm 40%". It can be changed in the settings.</summary>
    private static string Describe(BulbState state)
    {
        string light = state switch
        {
            { Mode: LightMode.White, Temperature: < 3300 } => "Warm",
            { Mode: LightMode.White, Temperature: < 5000 } => "Neutral",
            { Mode: LightMode.White } => "Cool",
            { Saturation: < 10 } => "White",
            { Hue: < 15 or >= 345 } => "Red",
            { Hue: < 45 } => "Orange",
            { Hue: < 70 } => "Yellow",
            { Hue: < 165 } => "Green",
            { Hue: < 200 } => "Cyan",
            { Hue: < 260 } => "Blue",
            { Hue: < 300 } => "Purple",
            _ => "Pink",
        };
        return $"{light} {state.Brightness}%";
    }
}
