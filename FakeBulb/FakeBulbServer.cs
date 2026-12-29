using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace FakeBulb;

public sealed record ReceivedCommand(string Method, string[] Parameters, long Timestamp);

/// <summary>A bulb on this computer that follows the Yeelight inter-operation spec, including its limits.</summary>
public sealed class FakeBulbServer : IAsyncDisposable
{
    private const int Quota = 60;

    private readonly Dictionary<string, string> _state;
    private readonly ConcurrentDictionary<Client, byte> _clients = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly TcpListener _listener;
    private readonly Socket _search = new(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
    private readonly Task _running;

    public FakeBulbServer(int port = 0, string model = "color", string name = "", string id = "0x0000000000000001")
    {
        Id = id;
        Model = model;
        _state = new()
        {
            ["power"] = "on", ["bright"] = "50", ["color_mode"] = "2", ["ct"] = "4000",
            ["rgb"] = model == "mono" ? "" : "16711680", ["hue"] = model == "mono" ? "" : "0",
            ["sat"] = model == "mono" ? "" : "100", ["name"] = name,
        };
        if (model == "mono")
            _state["ct"] = "";

        _listener = new TcpListener(IPAddress.Loopback, port);
        _listener.Start();
        _search.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        _running = Task.WhenAll(AcceptAsync(), AnswerSearchesAsync());
    }

    public string Id { get; }
    public string Model { get; }
    public IPEndPoint EndPoint => (IPEndPoint)_listener.LocalEndpoint;
    public IPEndPoint SearchEndPoint => (IPEndPoint)_search.LocalEndPoint!;
    public ConcurrentQueue<ReceivedCommand> Commands { get; } = new();
    public int Connections => _clients.Count;

    /// <summary>Wait this long before each answer.</summary>
    public TimeSpan Delay { get; set; }

    /// <summary>Answer this method with an error.</summary>
    public string? Refuse { get; set; }

    public string Support => Model == "mono"
        ? "get_prop set_power toggle set_bright set_scene"
        : "get_prop set_power toggle set_bright set_scene set_ct_abx set_rgb set_hsv";

    public string Get(string property)
    {
        lock (_state)
            return _state[property];
    }

    /// <summary>Changes the light as if someone used the phone app.</summary>
    public Task ChangeAsync(params (string Name, string Value)[] changes)
    {
        lock (_state)
        {
            foreach (var (name, value) in changes)
                _state[name] = value;
        }

        return BroadcastAsync(JsonSerializer.Serialize(new { method = "props", @params = changes.ToDictionary(c => c.Name, c => c.Value) }));
    }

    public Task BroadcastAsync(string line) => Task.WhenAll(_clients.Keys.Select(c => c.SendAsync(line)));

    /// <summary>Drops every connection. New ones are still accepted.</summary>
    public void Disconnect()
    {
        foreach (var client in _clients.Keys)
            client.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        _listener.Stop();
        _search.Dispose();
        Disconnect();
        await _running;
    }

    private async Task AcceptAsync()
    {
        try
        {
            while (true)
            {
                var client = new Client(await _listener.AcceptTcpClientAsync(_stop.Token));
                _clients.TryAdd(client, 0);
                _ = ServeAsync(client);
            }
        }
        catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException)
        {
        }
    }

    private async Task ServeAsync(Client client)
    {
        try
        {
            using var reader = new StreamReader(client.Stream);
            while (await reader.ReadLineAsync(_stop.Token) is { } line)
                await HandleAsync(client, line);
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException)
        {
        }
        finally
        {
            _clients.TryRemove(client, out _);
            client.Dispose();
        }
    }

    private async Task HandleAsync(Client client, string line)
    {
        using var json = JsonDocument.Parse(line);
        int id = json.RootElement.GetProperty("id").GetInt32();
        string method = json.RootElement.GetProperty("method").GetString()!;
        string[] parameters = json.RootElement.GetProperty("params").EnumerateArray().Select(p => p.ToString()).ToArray();
        Commands.Enqueue(new(method, parameters, Environment.TickCount64));

        if (Delay > TimeSpan.Zero)
            await Task.Delay(Delay, _stop.Token);

        if (!client.TakeQuota(Quota))
            await ErrorAsync("client quota exceeded");
        else if (method == Refuse || !Support.Split(' ').Contains(method))
            await ErrorAsync("method not supported");
        else if (method == "get_prop")
            await ReplyAsync(parameters.Select(p => _state.GetValueOrDefault(p, "")).ToArray());
        else if (method is "set_bright" or "set_ct_abx" or "set_rgb" or "set_hsv" && Get("power") == "off")
            await ErrorAsync("illegal request in off state");
        else
        {
            await ReplyAsync("ok");
            await ChangeAsync(Effect(method, parameters));
        }

        Task ReplyAsync(params string[] result) => client.SendAsync(JsonSerializer.Serialize(new { id, result }));
        Task ErrorAsync(string message) => client.SendAsync(JsonSerializer.Serialize(new { id, error = new { code = -1, message } }));
    }

    private (string, string)[] Effect(string method, string[] p) => (method, p[0]) switch
    {
        ("set_power", _) => [("power", p[0])],
        ("toggle", _) => [("power", Get("power") == "on" ? "off" : "on")],
        ("set_bright", _) => [("bright", p[0])],
        ("set_ct_abx", _) => [("ct", p[0]), ("color_mode", "2")],
        ("set_rgb", _) => [("rgb", p[0]), ("color_mode", "1")],
        ("set_hsv", _) => [("hue", p[0]), ("sat", p[1]), ("color_mode", "3")],
        ("set_scene", "ct") => [("power", "on"), ("ct", p[1]), ("bright", p[2]), ("color_mode", "2")],
        ("set_scene", "color") => [("power", "on"), ("rgb", p[1]), ("bright", p[2]), ("color_mode", "1")],
        ("set_scene", "hsv") => [("power", "on"), ("hue", p[1]), ("sat", p[2]), ("bright", p[3]), ("color_mode", "3")],
        _ => throw new NotSupportedException(method),
    };

    private async Task AnswerSearchesAsync()
    {
        var buffer = new byte[2048];
        try
        {
            while (true)
            {
                var request = await _search.ReceiveFromAsync(buffer, new IPEndPoint(IPAddress.Any, 0), _stop.Token);
                if (Encoding.ASCII.GetString(buffer, 0, request.ReceivedBytes).StartsWith("M-SEARCH", StringComparison.Ordinal))
                    await _search.SendToAsync(Encoding.UTF8.GetBytes(SearchResponse()), request.RemoteEndPoint, _stop.Token);
            }
        }
        catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException)
        {
        }
    }

    public string SearchResponse()
    {
        lock (_state)
        {
            return string.Join("\r\n",
                "HTTP/1.1 200 OK", "Cache-Control: max-age=3600", "Date: ", "Ext: ",
                string.Create(CultureInfo.InvariantCulture, $"Location: yeelight://{EndPoint}"),
                "Server: POSIX UPnP/1.0 YGLC/1", $"id: {Id}", $"model: {Model}", "fw_ver: 18", $"support: {Support}",
                $"power: {_state["power"]}", $"bright: {_state["bright"]}", $"color_mode: {_state["color_mode"]}",
                $"ct: {_state["ct"]}", $"rgb: {_state["rgb"]}", $"hue: {_state["hue"]}", $"sat: {_state["sat"]}",
                $"name: {_state["name"]}", "");
        }
    }

    private sealed class Client(TcpClient tcp) : IDisposable
    {
        private readonly SemaphoreSlim _writing = new(1);
        private readonly Queue<long> _recent = new();

        public NetworkStream Stream { get; } = tcp.GetStream();

        public bool TakeQuota(int quota)
        {
            long now = Environment.TickCount64;
            while (_recent.TryPeek(out long oldest) && now - oldest >= 60_000)
                _recent.Dequeue();
            _recent.Enqueue(now);
            return _recent.Count <= quota;
        }

        public async Task SendAsync(string line)
        {
            await _writing.WaitAsync();
            try
            {
                await Stream.WriteAsync(Encoding.UTF8.GetBytes(line + "\r\n"));
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException)
            {
            }
            finally
            {
                _writing.Release();
            }
        }

        public void Dispose() => tcp.Dispose();
    }
}
