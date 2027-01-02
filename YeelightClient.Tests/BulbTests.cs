using System.Net;
using YeelightClient.Settings;

namespace YeelightClient.Tests;

public class BulbTests
{
    internal static async Task WithBulbAsync(FakeBulbServer fake, Func<Bulb, Task> test)
    {
        await using (fake)
        {
            await using var bulb = new Bulb("test", new BulbConnection(fake.EndPoint));
            bulb.Start();
            await Wait.UntilAsync(() => bulb.IsOnline && bulb.IsOn, "online");
            await test(bulb);
        }
    }

    private static int Count(FakeBulbServer fake, string method) => fake.Commands.Count(c => c.Method == method);

    [Fact]
    public Task Follows_changes_made_elsewhere() => Ui.RunAsync(() =>
    {
        var fake = new FakeBulbServer();
        return WithBulbAsync(fake, async bulb =>
        {
            await fake.ChangeAsync(("power", "off"), ("bright", "10"));
            await Wait.UntilAsync(() => !bulb.IsOn && bulb.Brightness == 10, "change shown");
        });
    });

    [Fact]
    public Task Shows_a_change_at_once_and_keeps_it() => Ui.RunAsync(() =>
    {
        var fake = new FakeBulbServer { Delay = TimeSpan.FromMilliseconds(200) };
        return WithBulbAsync(fake, async bulb =>
        {
            var switching = bulb.SetPowerAsync(false, TimeSpan.Zero);
            Assert.False(bulb.IsOn);
            Assert.Equal("on", fake.Get("power"));
            await switching;
            Assert.False(bulb.IsOn);
            Assert.Equal("off", fake.Get("power"));
        });
    });

    [Fact]
    public Task Undoes_a_change_the_bulb_refuses() => Ui.RunAsync(() =>
    {
        var fake = new FakeBulbServer { Refuse = "set_power" };
        return WithBulbAsync(fake, async bulb =>
        {
            await bulb.SetPowerAsync(false, TimeSpan.Zero);
            Assert.True(bulb.IsOn);
            Assert.NotNull(bulb.Error);
        });
    });

    [Fact]
    public Task Dragging_shows_every_value_but_sends_few() => Ui.RunAsync(() =>
    {
        var fake = new FakeBulbServer();
        return WithBulbAsync(fake, async bulb =>
        {
            for (int value = 1; value <= 100; value++)
            {
                bulb.Brightness = value;
                await Task.Delay(10);
                Assert.Equal(value, bulb.Brightness); // Answers to earlier values must not move the slider back.
            }

            await Wait.UntilAsync(() => fake.Get("bright") == "100", "last value sent");
            await Task.Delay(600);
            Assert.Equal(100, bulb.Brightness);
            Assert.InRange(Count(fake, "set_bright"), 2, 8);
        });
    });

    [Fact]
    public Task Applies_presets_even_when_off() => Ui.RunAsync(() =>
    {
        var fake = new FakeBulbServer();
        return WithBulbAsync(fake, async bulb =>
        {
            await bulb.SetPowerAsync(false, TimeSpan.Zero);
            await bulb.ApplyAsync(new BulbState { Mode = LightMode.Color, Hue = 200, Saturation = 80, Brightness = 30 });
            Assert.Equal(("on", "200", "80", "30"), (fake.Get("power"), fake.Get("hue"), fake.Get("sat"), fake.Get("bright")));
            Assert.True(bulb.IsOn && bulb.ShowsColor);
        });
    });

    [Fact]
    public Task A_color_preset_only_dims_a_simple_bulb() => Ui.RunAsync(() =>
    {
        var fake = new FakeBulbServer(model: "mono");
        return WithBulbAsync(fake, async bulb =>
        {
            Assert.False(bulb.SupportsColor || bulb.SupportsWhite);
            await bulb.ApplyAsync(new BulbState { Mode = LightMode.Color, Hue = 200, Brightness = 30 });
            await Wait.UntilAsync(() => fake.Get("bright") == "30", "dimmed");
            Assert.Null(bulb.Error);
        });
    });

    [Fact]
    public Task Remembers_bulbs_and_names() => Ui.RunAsync(async () =>
    {
        using var folder = new TemporaryFolder();
        await using var fake = new FakeBulbServer(id: "0x7", name: "From the bulb");
        Assert.True(SsdpResponse.TryParse(fake.SearchResponse(), out var response));

        var store = new SettingsStore(folder.Settings);
        await using (var manager = new BulbManager(store, searchNetwork: false))
        {
            var manual = manager.AddByAddress(fake.EndPoint);
            manager.AddOrUpdate(response); // The same bulb, now found by a search.
            Assert.Same(manual, Assert.Single(manager.Bulbs));
            Assert.Equal("0x7", manual.Id);
            Assert.Equal("From the bulb", manual.Name);
            manual.CustomName = "Işık ";
            store.SaveNow();
        }

        var loaded = new SettingsStore(folder.Settings);
        await using (var manager = new BulbManager(loaded, searchNetwork: false))
        {
            var bulb = Assert.Single(manager.Bulbs);
            Assert.Equal(("0x7", "Işık", "color", true), (bulb.Id, bulb.Name, bulb.Model, bulb.SupportsColor));
            Assert.Equal("color", Assert.Single(loaded.Current.Bulbs).Model);
        }
    });

    [Fact]
    public Task Toggle_all_switches_off_first() => Ui.RunAsync(async () =>
    {
        using var folder = new TemporaryFolder();
        await using var one = new FakeBulbServer();
        await using var two = new FakeBulbServer();
        await two.ChangeAsync(("power", "off"));
        await using var manager = new BulbManager(new SettingsStore(folder.Settings), searchNetwork: false);
        manager.AddByAddress(one.EndPoint);
        manager.AddByAddress(two.EndPoint);
        await Wait.UntilAsync(() => manager.Bulbs.All(b => b.IsOnline) && manager.Bulbs[0].IsOn, "online");

        await manager.ToggleAllAsync();
        Assert.Equal(("off", "off"), (one.Get("power"), two.Get("power")));
        await manager.ToggleAllAsync();
        Assert.Equal(("on", "on"), (one.Get("power"), two.Get("power")));
    });

    [Fact]
    public Task Acts_at_once_when_a_light_is_online() => Ui.RunAsync(async () =>
    {
        using var folder = new TemporaryFolder();
        await using var fake = new FakeBulbServer();
        await using var manager = new BulbManager(new SettingsStore(folder.Settings), searchNetwork: false);
        manager.AddByAddress(fake.EndPoint);
        await Wait.UntilAsync(() => manager.AnyOn, "online");

        bool ran = false;
        _ = manager.RunWhenOnlineAsync(() => ran = true);
        Assert.True(ran);
    });

    [Fact]
    public Task Waits_for_lights_that_were_just_powered_on() => Ui.RunAsync(async () =>
    {
        using var folder = new TemporaryFolder();
        var endPoints = await UnusedEndPointsAsync();
        await using var manager = new BulbManager(new SettingsStore(folder.Settings), searchNetwork: false);
        manager.AddByAddress(endPoints.First);
        manager.AddByAddress(endPoints.Second);

        // Pressed twice, which must not switch the lights twice.
        var waiting = manager.RunWhenOnlineAsync(() => _ = manager.ToggleAllAsync());
        await Task.Delay(300);
        await manager.RunWhenOnlineAsync(() => _ = manager.ToggleAllAsync());
        Assert.False(waiting.IsCompleted);

        await using var one = new FakeBulbServer(endPoints.First.Port);
        await using var two = new FakeBulbServer(endPoints.Second.Port);
        await waiting;
        await Wait.UntilAsync(() => one.Get("power") == "off" && two.Get("power") == "off", "both switched off");
        await Task.Delay(300);
        Assert.Equal((1, 1), (Count(one, "set_power"), Count(two, "set_power")));
    });

    [Fact]
    public Task Gives_up_when_no_light_turns_up() => Ui.RunAsync(async () =>
    {
        using var folder = new TemporaryFolder();
        var endPoint = (await UnusedEndPointsAsync()).First;
        await using var manager = new BulbManager(new SettingsStore(folder.Settings), searchNetwork: false)
        {
            FindDuration = TimeSpan.FromMilliseconds(300),
        };
        manager.AddByAddress(endPoint);

        bool ran = false;
        await manager.RunWhenOnlineAsync(() => ran = true);
        Assert.False(ran);

        // A light that comes online much later must not change out of the blue, but the next press works.
        await using var fake = new FakeBulbServer(endPoint.Port);
        manager.RetryOffline();
        await Wait.UntilAsync(() => manager.AnyOn, "online");
        Assert.False(ran);
        await manager.RunWhenOnlineAsync(() => ran = true);
        Assert.True(ran);
    });

    /// <summary>The addresses of lights that have no power yet.</summary>
    private static async Task<(IPEndPoint First, IPEndPoint Second)> UnusedEndPointsAsync()
    {
        // Both are open at the same time, so they cannot get the same port.
        await using var one = new FakeBulbServer();
        await using var two = new FakeBulbServer();
        return (one.EndPoint, two.EndPoint);
    }
}

/// <summary>In a class of its own so that it runs next to the others; it is slow by nature.</summary>
public class LongDragTests
{
    [Fact]
    public Task A_very_long_drag_still_leaves_room_to_switch_off() => Ui.RunAsync(() =>
    {
        var fake = new FakeBulbServer();
        return BulbTests.WithBulbAsync(fake, async bulb =>
        {
            // 18 seconds would be 45 commands at full speed; the reserve must hold it at 40.
            var end = Environment.TickCount64 + 18_000;
            for (int i = 0; Environment.TickCount64 < end; i++)
            {
                bulb.Brightness = 1 + i % 100;
                await Task.Delay(15);
            }
            bulb.Brightness = 77;

            await Wait.UntilAsync(() => fake.Get("bright") == "77", "last value sent");
            await bulb.SetPowerAsync(false, TimeSpan.Zero);
            Assert.Equal("off", fake.Get("power"));
            Assert.Null(bulb.Error);
            // At most the unreserved ones, then the last value and the switch.
            Assert.InRange(fake.Commands.Count, 30, CommandLimiter.Quota - CommandLimiter.Reserved + 2);
        });
    });
}
