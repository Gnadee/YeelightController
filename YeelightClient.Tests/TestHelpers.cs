using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Windows.Threading;

namespace YeelightClient.Tests;

internal static class Ui
{
    /// <summary>Runs a test on its own WPF thread, as the app does.</summary>
    public static Task RunAsync(Func<Task> test)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.BeginInvoke(async () =>
            {
                try
                {
                    await test();
                    done.SetResult();
                }
                catch (Exception e)
                {
                    done.SetException(ExceptionDispatchInfo.Capture(e).SourceException);
                }
                dispatcher.InvokeShutdown();
            });
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }
}

internal static class Wait
{
    public static async Task UntilAsync(Func<bool> condition, string what, int milliseconds = 5000)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            if (watch.ElapsedMilliseconds > milliseconds)
                Assert.Fail($"Waited {milliseconds} ms for: {what}");
            await Task.Delay(10);
        }
    }
}

internal sealed class ManualTime : TimeProvider
{
    private long _now;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() => _now;
    public void Advance(TimeSpan time) => _now += time.Ticks;
}

/// <summary>A folder that is deleted after the test.</summary>
internal sealed class TemporaryFolder : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("yeelight-test-").FullName;
    public string Settings => System.IO.Path.Combine(Path, "settings.json");
    public void Dispose() => Directory.Delete(Path, recursive: true);
}
