namespace YeelightClient.Yeelight;

/// <summary>
/// Counts commands on one connection. The bulb accepts 60 per minute and rejects the rest.
/// Slider movement may not use the last few, so switching a light off always gets through.
/// </summary>
internal sealed class CommandLimiter(TimeProvider time)
{
    public const int Quota = 60;
    public const int Reserved = 20;
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    private readonly Queue<long> _sent = new();

    /// <summary>Whether a command that could also be skipped may be sent now.</summary>
    public bool HasSpare => Used < Quota - Reserved;

    public bool TryTake()
    {
        lock (_sent)
        {
            if (Used >= Quota)
                return false;
            _sent.Enqueue(time.GetTimestamp());
            return true;
        }
    }

    private int Used
    {
        get
        {
            lock (_sent)
            {
                while (_sent.TryPeek(out long oldest) && time.GetElapsedTime(oldest) >= Window)
                    _sent.Dequeue();
                return _sent.Count;
            }
        }
    }
}
