using YeelightClient.Settings;

namespace YeelightClient.Tests;

public class SettingsTests
{
    [Theory]
    [InlineData("{ \"Bulbs\": [")]
    [InlineData("{ \"Bulbs\": null }")]
    [InlineData("not json")]
    public void Sets_a_damaged_file_aside(string content)
    {
        using var folder = new TemporaryFolder();
        File.WriteAllText(folder.Settings, content);

        var store = new SettingsStore(folder.Settings);

        Assert.Empty(store.Current.Bulbs);
        Assert.Equal(content, File.ReadAllText(folder.Settings + ".damaged"));
        Assert.False(File.Exists(folder.Settings));
    }

    [Fact]
    public Task Saves_everything() => Ui.RunAsync(async () =>
    {
        using var folder = new TemporaryFolder();
        var store = new SettingsStore(folder.Settings);
        store.Current.FadeMilliseconds = 900;
        store.Current.Hotkeys[HotkeyAction.ToggleAll] = "Ctrl+Alt+L";
        store.Current.Presets.Add(Preset.From(new BulbState { Mode = LightMode.Color, Hue = 230, Brightness = 70 }));
        store.SaveSoon();
        await Wait.UntilAsync(() => File.Exists(folder.Settings), "saved");

        var loaded = new SettingsStore(folder.Settings).Current;
        Assert.Equal(900, loaded.FadeMilliseconds);
        Assert.Equal("Ctrl+Alt+L", loaded.Hotkeys[HotkeyAction.ToggleAll]);
        var preset = Assert.Single(loaded.Presets);
        Assert.Equal(("Blue 70%", LightMode.Color, 230), (preset.Name, preset.Mode, preset.Hue));
    });
}
