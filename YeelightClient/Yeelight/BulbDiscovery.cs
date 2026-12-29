using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace YeelightClient.Yeelight;

/// <summary>Searches the local network for bulbs.</summary>
internal static class BulbDiscovery
{
    private static readonly IPEndPoint Multicast = new(IPAddress.Parse("239.255.255.250"), 1982);

    private static readonly byte[] Request = Encoding.ASCII.GetBytes(
        "M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1982\r\nMAN: \"ssdp:discover\"\r\nST: wifi_bulb");

    /// <summary>
    /// Asks on every active network, so a VPN or virtual adapter cannot hide the bulbs.
    /// Returns when <paramref name="duration"/> has passed. Having no network is not an error.
    /// </summary>
    public static Task SearchAsync(Action<SsdpResponse> found, TimeSpan duration, CancellationToken cancel) =>
        SearchAsync(LocalAddresses(), Multicast, found, duration, cancel);

    internal static async Task SearchAsync(
        IEnumerable<IPAddress> localAddresses, IPEndPoint target,
        Action<SsdpResponse> found, TimeSpan duration, CancellationToken cancel)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        stop.CancelAfter(duration);
        await Task.WhenAll(localAddresses.Select(address => SearchFromAsync(address, target, found, stop.Token)))
            .ConfigureAwait(false);
    }

    private static async Task SearchFromAsync(
        IPAddress local, IPEndPoint target, Action<SsdpResponse> found, CancellationToken stop)
    {
        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            socket.Bind(new IPEndPoint(local, 0));

            var receiving = ReceiveAsync(socket, found, stop);

            // UDP gets lost, so ask three times.
            for (int i = 0; i < 3; i++)
            {
                await socket.SendToAsync(Request, target, stop).ConfigureAwait(false);
                await Task.Delay(150, stop).ConfigureAwait(false);
            }

            await receiving.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Time is up.
        }
        catch (SocketException e)
        {
            Log.Write($"Search from {local} failed: {e.SocketErrorCode}");
        }
    }

    private static async Task ReceiveAsync(Socket socket, Action<SsdpResponse> found, CancellationToken stop)
    {
        var buffer = new byte[4096];
        var anyone = new IPEndPoint(IPAddress.Any, 0);
        try
        {
            while (true)
            {
                int length;
                try
                {
                    length = (await socket.ReceiveFromAsync(buffer, anyone, stop).ConfigureAwait(false)).ReceivedBytes;
                }
                catch (SocketException e) when (e.SocketErrorCode is SocketError.ConnectionReset or SocketError.MessageSize)
                {
                    continue; // About one datagram only; the socket still works.
                }

                if (SsdpResponse.TryParse(Encoding.UTF8.GetString(buffer, 0, length), out var response))
                    found(response);
            }
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException)
        {
            // Time is up, or the network went away.
        }
    }

    private static List<IPAddress> LocalAddresses()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up
                    && n.NetworkInterfaceType != NetworkInterfaceType.Loopback
                    && n.SupportsMulticast)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Select(a => a.Address)
                .Where(a => a.AddressFamily == AddressFamily.InterNetwork)
                .ToList();
        }
        catch (NetworkInformationException e)
        {
            Log.Write($"Could not list networks: {e.Message}");
            return [];
        }
    }
}
