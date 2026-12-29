namespace YeelightClient.Tests;

public class LimiterTests
{
    [Fact]
    public void Never_exceeds_the_quota_in_any_minute()
    {
        var time = new ManualTime();
        var limiter = new CommandLimiter(time);

        for (int i = 0; i < CommandLimiter.Quota; i++)
        {
            Assert.True(limiter.TryTake());
            time.Advance(TimeSpan.FromMilliseconds(100));
        }
        Assert.False(limiter.TryTake());

        time.Advance(TimeSpan.FromSeconds(54));
        Assert.True(limiter.TryTake()); // Only the first one is a minute old.
        Assert.False(limiter.TryTake());
    }

    [Fact]
    public void Keeps_a_reserve_for_important_commands()
    {
        var limiter = new CommandLimiter(new ManualTime());
        for (int i = 0; i < CommandLimiter.Quota - CommandLimiter.Reserved; i++)
        {
            Assert.True(limiter.HasSpare);
            limiter.TryTake();
        }
        Assert.False(limiter.HasSpare);
        Assert.True(limiter.TryTake());
    }

    [Fact]
    public Task Sends_first_and_last_value_but_not_everything() => Ui.RunAsync(async () =>
    {
        List<int> sent = [];
        var sender = new LatestValueSender<int>(TimeSpan.FromMilliseconds(50), () => true, v => { sent.Add(v); return Task.CompletedTask; });

        var sending = sender.SubmitAsync(1);
        for (int i = 2; i <= 40; i++)
        {
            await Task.Delay(5);
            _ = sender.SubmitAsync(i);
        }
        await sending;

        Assert.Equal(1, sent[0]);
        Assert.Equal(40, sent[^1]);
        Assert.InRange(sent.Count, 3, 20);
        Assert.False(sender.IsBusy);
    });

    [Fact]
    public Task Sends_only_the_resting_value_when_quota_is_low() => Ui.RunAsync(async () =>
    {
        List<int> sent = [];
        var sender = new LatestValueSender<int>(TimeSpan.FromMilliseconds(100), () => false, v => { sent.Add(v); return Task.CompletedTask; });

        var sending = sender.SubmitAsync(1);
        _ = sender.SubmitAsync(2);
        _ = sender.SubmitAsync(3);
        await sending;

        Assert.Equal([3], sent);
    });
}
