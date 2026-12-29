using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace YeelightClient.Yeelight;

/// <summary>
/// Keeps one TCP connection to a bulb open and restores it when it drops.
/// Events are raised on background threads.
/// </summary>
internal sealed class BulbConnection : IAsyncDisposable
{
    private static readonly string[] StateProperties = ["power", "bright", "color_mode", "ct", "rgb", "hue", "sat", "name"];

    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _retryNow = new(0);
    private readonly TimeProvider _time;
    private volatile IPEndPoint _endPoint;
    private volatile Session? _session;
    private Task _running = Task.CompletedTask;

    public BulbConnection(IPEndPoint endPoint, TimeProvider? time = null)
    {
        _endPoint = endPoint;
        _time = time ?? TimeProvider.System;
    }

    // Tests shorten these.
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(3);
    public TimeSpan MinRetryDelay { get; init; } = TimeSpan.FromSeconds(2);
    public TimeSpan MaxRetryDelay { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>The bulb reported new values, after connecting or because something changed it.</summary>
    public event Action<IReadOnlyDictionary<string, string>>? PropertiesReceived;

    public event Action<bool>? OnlineChanged;

    public bool IsOnline => _session is not null;

    /// <inheritdoc cref="CommandLimiter.HasSpare"/>
    public bool HasSpareQuota => _session?.Limiter.HasSpare ?? false;

    public IPEndPoint EndPoint => _endPoint;

    public void Start() => _running = Task.Run(RunAsync);

    /// <summary>Moves to a new address, for example after the router assigned another one.</summary>
    public void MoveTo(IPEndPoint endPoint)
    {
        if (endPoint.Equals(_endPoint))
            return;
        _endPoint = endPoint;
        Reconnect();
    }

    /// <summary>Drops the current connection, which may be dead after sleep or a network change, and connects again.</summary>
    public void Reconnect()
    {
        _session?.Dispose();
        _retryNow.Release();
    }

    /// <summary>If offline, tries again now instead of waiting for the next retry.</summary>
    public void RetryNow()
    {
        if (!IsOnline && _retryNow.CurrentCount == 0)
            _retryNow.Release();
    }

    /// <exception cref="BulbException">The bulb is offline, did not answer or refused.</exception>
    public Task SendAsync(string method, params object[] parameters) =>
        _session is { } session
            ? session.SendAsync(method, parameters)
            : Task.FromException(new BulbException("This bulb is offline."));

    private async Task RunAsync()
    {
        var delay = MinRetryDelay;
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                using var session = await Session.OpenAsync(_endPoint, Timeout, new CommandLimiter(_time), _stop.Token).ConfigureAwait(false);
                var reading = session.ReadAsync(properties => PropertiesReceived?.Invoke(properties), _stop.Token);

                string[] values = await session.SendAsync("get_prop", StateProperties).ConfigureAwait(false);
                PropertiesReceived?.Invoke(StateProperties.Zip(values)
                    .Where(p => p.Second.Length > 0)
                    .ToDictionary(p => p.First, p => p.Second));

                // Only now is it known to work, so only now may the next retry be quick again.
                delay = MinRetryDelay;
                _session = session;
                OnlineChanged?.Invoke(true);

                await reading.ConfigureAwait(false);
            }
            catch (Exception e) when (e is BulbException or SocketException or IOException or OperationCanceledException or ObjectDisposedException)
            {
                // Offline. Try again below.
            }

            if (_session is not null)
            {
                _session = null;
                OnlineChanged?.Invoke(false);
            }

            try
            {
                bool asked = await _retryNow.WaitAsync(delay, _stop.Token).ConfigureAwait(false);
                while (_retryNow.Wait(0))
                {
                }
                delay = asked ? MinRetryDelay : TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, MaxRetryDelay.Ticks));
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        _session?.Dispose();
        await _running.ConfigureAwait(false);
        _stop.Dispose();
        _retryNow.Dispose();
    }

    /// <summary>One open connection. Everything tied to it lives here, so nothing can leak into the next one.</summary>
    private sealed class Session : IDisposable
    {
        private readonly TcpClient _client;
        private readonly NetworkStream _stream;
        private readonly TimeSpan _timeout;
        private readonly SemaphoreSlim _writing = new(1);
        private readonly Dictionary<int, TaskCompletionSource<string[]>> _waiting = [];
        private int _lastId;
        private bool _closed;

        private Session(TcpClient client, TimeSpan timeout, CommandLimiter limiter)
        {
            _client = client;
            _stream = client.GetStream();
            _timeout = timeout;
            Limiter = limiter;
        }

        public CommandLimiter Limiter { get; }

        public static async Task<Session> OpenAsync(IPEndPoint endPoint, TimeSpan timeout, CommandLimiter limiter, CancellationToken cancel)
        {
            var client = new TcpClient(endPoint.AddressFamily) { NoDelay = true };
            try
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                limit.CancelAfter(timeout);
                await client.ConnectAsync(endPoint, limit.Token).ConfigureAwait(false);

                // Notices a bulb that lost power, which never closes the connection itself.
                client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
                client.Client.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, 15);
                client.Client.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, 3);
                client.Client.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount, 3);
                return new Session(client, timeout, limiter);
            }
            catch
            {
                client.Dispose();
                throw;
            }
        }

        public async Task<string[]> SendAsync(string method, object[] parameters)
        {
            if (!Limiter.TryTake())
                throw new BulbException("Too many changes at once. Wait a few seconds.");

            var reply = new TaskCompletionSource<string[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            int id;
            lock (_waiting)
            {
                if (_closed)
                    throw new BulbException("This bulb is offline.");
                id = ++_lastId;
                _waiting.Add(id, reply);
            }

            try
            {
                byte[] line = [.. JsonSerializer.SerializeToUtf8Bytes(new { id, method, @params = parameters }), (byte)'\r', (byte)'\n'];
                await _writing.WaitAsync().ConfigureAwait(false);
                try
                {
                    await _stream.WriteAsync(line).AsTask().WaitAsync(_timeout).ConfigureAwait(false);
                }
                finally
                {
                    _writing.Release();
                }

                return await reply.Task.WaitAsync(_timeout).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                Dispose(); // The connection is dead. Closing it starts a reconnect.
                throw new BulbException("The bulb did not answer.");
            }
            catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException)
            {
                Dispose();
                throw new BulbException("The connection to the bulb was lost.");
            }
            finally
            {
                lock (_waiting)
                    _waiting.Remove(id);
            }
        }

        /// <summary>Handles everything the bulb sends. Completes when the connection ends.</summary>
        public async Task ReadAsync(Action<IReadOnlyDictionary<string, string>> notify, CancellationToken cancel)
        {
            try
            {
                using var reader = new StreamReader(_stream, Encoding.UTF8);
                while (await reader.ReadLineAsync(cancel).ConfigureAwait(false) is { } line)
                    Handle(line, notify);
            }
            catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException or OperationCanceledException)
            {
                // Closed by either side.
            }
            finally
            {
                Dispose();
            }
        }

        private void Handle(string line, Action<IReadOnlyDictionary<string, string>> notify)
        {
            try
            {
                using var json = JsonDocument.Parse(line);
                var root = json.RootElement;

                if (root.TryGetProperty("id", out var idValue) && idValue.TryGetInt32(out int id))
                {
                    TaskCompletionSource<string[]>? reply;
                    lock (_waiting)
                        _waiting.TryGetValue(id, out reply);

                    if (root.TryGetProperty("error", out var error))
                    {
                        string message = error.TryGetProperty("message", out var text) ? text.ToString() : "unknown error";
                        reply?.TrySetException(new BulbException($"The bulb refused: {message}."));
                    }
                    else if (root.TryGetProperty("result", out var result))
                    {
                        reply?.TrySetResult(result.EnumerateArray().Select(v => v.ToString()).ToArray());
                    }
                }
                else if (root.TryGetProperty("method", out var method) && method.ValueEquals("props"))
                {
                    notify(root.GetProperty("params").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.ToString()));
                }
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or ArgumentException)
            {
                Log.Write($"Ignored a message that could not be read: {line}");
            }
        }

        public void Dispose()
        {
            lock (_waiting)
            {
                if (_closed)
                    return;
                _closed = true;
                foreach (var reply in _waiting.Values)
                    reply.TrySetException(new BulbException("The connection to the bulb was lost."));
            }
            _client.Dispose();
        }
    }
}
