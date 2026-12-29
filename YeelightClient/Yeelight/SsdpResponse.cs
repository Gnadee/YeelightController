using System.Diagnostics.CodeAnalysis;
using System.Net;

namespace YeelightClient.Yeelight;

/// <summary>A bulb's answer to a search on the local network.</summary>
internal sealed record SsdpResponse(string Id, IPEndPoint EndPoint, IReadOnlyDictionary<string, string> Properties)
{
    public const int DefaultPort = 55443;
    private const string Scheme = "yeelight://";

    public string Model => Properties.GetValueOrDefault("model", "");

    public IReadOnlySet<string> Support =>
        Properties.GetValueOrDefault("support", "").Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet();

    public static bool TryParse(string text, [NotNullWhen(true)] out SsdpResponse? response)
    {
        response = null;

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in text.Split('\n').Skip(1))
        {
            int colon = line.IndexOf(':');
            if (colon > 0)
                headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
        }

        if (!headers.TryGetValue("id", out var id) || id.Length == 0
            || !headers.TryGetValue("location", out var location)
            || !location.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase)
            || !TryParseEndPoint(location[Scheme.Length..].TrimEnd('/'), out var endPoint))
            return false;

        response = new SsdpResponse(id, endPoint, headers);
        return true;
    }

    /// <summary>Accepts "192.168.1.20" and "192.168.1.20:55443".</summary>
    public static bool TryParseEndPoint(string text, [NotNullWhen(true)] out IPEndPoint? endPoint)
    {
        endPoint = null;
        text = text.Trim();

        // IPAddress also accepts short forms such as "5", which here is a typo rather than an address.
        if (text.Split(':')[0].Count(c => c == '.') != 3 || !IPEndPoint.TryParse(text, out var parsed))
            return false;

        endPoint = parsed.Port == 0 ? new IPEndPoint(parsed.Address, DefaultPort) : parsed;
        return true;
    }
}
