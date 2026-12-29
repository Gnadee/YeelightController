namespace YeelightClient.Yeelight;

/// <summary>
/// Turns a stream of slider values into few commands: the first value goes out at once, then at most one per
/// interval. Values in between are dropped, but the last one is always sent. Use from one thread (the UI thread).
/// </summary>
internal sealed class LatestValueSender<T>(TimeSpan interval, Func<bool> hasSpareQuota, Func<T, Task> send)
{
    private T _latest = default!;
    private int _version;

    /// <summary>Whether a value is still waiting or on its way.</summary>
    public bool IsBusy { get; private set; }

    /// <summary>Completes once the last value has been sent, for the call that started sending; at once for the others.</summary>
    public async Task SubmitAsync(T value)
    {
        _latest = value;
        _version++;
        if (IsBusy)
            return;

        IsBusy = true;
        try
        {
            int sent = 0;
            bool settled = false;
            while (sent != _version)
            {
                int current = _version;

                // When quota runs low, wait until the slider rests instead of spending it on the way.
                if (settled || hasSpareQuota())
                {
                    await send(_latest);
                    sent = current;
                }

                await Task.Delay(interval);
                settled = current == _version;
            }
        }
        finally
        {
            IsBusy = false;
        }
    }
}
