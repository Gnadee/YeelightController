using System.Net;

namespace YeelightClient.Tests;

public class ConnectionTests
{
    private static BulbConnection Connect(IPEndPoint endPoint) => new(endPoint)
    {
        Timeout = TimeSpan.FromMilliseconds(500),
        MinRetryDelay = TimeSpan.FromMilliseconds(50),
        MaxRetryDelay = TimeSpan.FromMilliseconds(200),
    };

    [Fact]
    public async Task Reads_the_state_after_connecting()
    {
        await using var fake = new FakeBulbServer(name: "Desk lamp");
        await using var connection = Connect(fake.EndPoint);
        IReadOnlyDictionary<string, string>? received = null;
        connection.PropertiesReceived += p => received = p;
        connection.Start();

        await Wait.UntilAsync(() => connection.IsOnline, "online");
        Assert.Equal("on", received!["power"]);
        Assert.Equal("50", received["bright"]);
        Assert.Equal("Desk lamp", received["name"]);
    }

    [Fact]
    public async Task Survives_messages_it_cannot_read()
    {
        await using var fake = new FakeBulbServer();
        await using var connection = Connect(fake.EndPoint);
        connection.Start();
        await Wait.UntilAsync(() => connection.IsOnline, "online");

        foreach (string line in new[] { "garbage", "{}", "[]", "5", "{\"method\":\"props\"}", "{\"method\":\"props\",\"params\":3}", "{\"id\":9999,\"result\":[]}", "" })
            await fake.BroadcastAsync(line);

        await connection.SendAsync("set_power", "off", "sudden", 0);
        Assert.Equal("off", fake.Get("power"));
        Assert.Equal(1, fake.Connections);
    }

    [Fact]
    public async Task Refusals_are_reported()
    {
        await using var fake = new FakeBulbServer { Refuse = "set_power" };
        await using var connection = Connect(fake.EndPoint);
        connection.Start();
        await Wait.UntilAsync(() => connection.IsOnline, "online");

        var error = await Assert.ThrowsAsync<BulbException>(() => connection.SendAsync("set_power", "off", "sudden", 0));
        Assert.Contains("method not supported", error.Message);
        Assert.True(connection.IsOnline);
    }

    [Fact]
    public async Task Offline_bulbs_fail_at_once()
    {
        await using var connection = Connect(new IPEndPoint(IPAddress.Loopback, 1));
        connection.Start();
        var sending = connection.SendAsync("toggle");
        Assert.True(sending.IsFaulted);
        await Assert.ThrowsAsync<BulbException>(() => sending);
    }

    [Fact]
    public async Task Comes_back_after_the_connection_drops()
    {
        await using var fake = new FakeBulbServer();
        await using var connection = Connect(fake.EndPoint);
        List<bool> changes = [];
        connection.OnlineChanged += online => { lock (changes) changes.Add(online); };
        connection.Start();
        await Wait.UntilAsync(() => connection.IsOnline, "online");

        fake.Disconnect();
        await Wait.UntilAsync(() => { lock (changes) return changes.Count == 3; }, "offline and online again");
        Assert.Equal([true, false, true], changes);
        await connection.SendAsync("toggle");
    }

    [Fact]
    public async Task Comes_back_after_the_bulb_restarts()
    {
        var fake = new FakeBulbServer();
        var endPoint = fake.EndPoint;
        await using var connection = Connect(endPoint);
        connection.Start();
        await Wait.UntilAsync(() => connection.IsOnline, "online");

        await fake.DisposeAsync();
        await Wait.UntilAsync(() => !connection.IsOnline, "offline");

        await using var restarted = new FakeBulbServer(endPoint.Port);
        await Wait.UntilAsync(() => connection.IsOnline, "online again");
    }

    [Fact]
    public async Task A_silent_bulb_counts_as_lost()
    {
        await using var fake = new FakeBulbServer();
        await using var connection = Connect(fake.EndPoint);
        connection.Start();
        await Wait.UntilAsync(() => connection.IsOnline, "online");

        fake.Delay = TimeSpan.FromSeconds(30);
        await Assert.ThrowsAsync<BulbException>(() => connection.SendAsync("toggle"));
        await Wait.UntilAsync(() => !connection.IsOnline, "offline");

        fake.Delay = TimeSpan.Zero;
        await Wait.UntilAsync(() => connection.IsOnline, "online again");
    }

    [Fact]
    public async Task Moves_to_a_new_address()
    {
        await using var first = new FakeBulbServer();
        await using var second = new FakeBulbServer();
        await using var connection = Connect(first.EndPoint);
        connection.Start();
        await Wait.UntilAsync(() => connection.IsOnline, "online");

        connection.MoveTo(second.EndPoint);
        await Wait.UntilAsync(() => second.Connections == 1 && first.Connections == 0 && connection.IsOnline, "moved");
    }

    [Fact]
    public async Task Finds_bulbs_on_the_network()
    {
        await using var fake = new FakeBulbServer(id: "0xabc", name: "Found");
        List<SsdpResponse> found = [];
        await BulbDiscovery.SearchAsync([IPAddress.Loopback], fake.SearchEndPoint,
            r => { lock (found) found.Add(r); }, TimeSpan.FromMilliseconds(700), CancellationToken.None);

        Assert.NotEmpty(found);
        Assert.All(found, r => Assert.Equal(("0xabc", fake.EndPoint), (r.Id, r.EndPoint)));
    }

    [Fact]
    public Task Having_no_network_is_not_an_error() =>
        BulbDiscovery.SearchAsync([], new IPEndPoint(IPAddress.Loopback, 9), _ => { }, TimeSpan.FromSeconds(5), CancellationToken.None);
}
