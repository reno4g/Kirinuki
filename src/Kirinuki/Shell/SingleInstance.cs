namespace Kirinuki.Shell;

/// <summary>
/// First instance owns a mutex; later launches signal it (so it shows its window) and exit.
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    private const string MutexName = @"Local\Kirinuki.Singleton";
    private const string ShowEventName = @"Local\Kirinuki.Show";

    private readonly Mutex _mutex;
    private readonly EventWaitHandle _showEvent;
    private readonly CancellationTokenSource _stop = new();

    private SingleInstance(Mutex mutex, EventWaitHandle showEvent)
    {
        _mutex = mutex;
        _showEvent = showEvent;
    }

    /// <summary>Returns null (after signalling the running instance) when another instance is running.</summary>
    public static SingleInstance? TryAcquire()
    {
        var mutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
        var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        if (createdNew) return new SingleInstance(mutex, showEvent);

        showEvent.Set();
        showEvent.Dispose();
        mutex.Dispose();
        return null;
    }

    /// <summary>Invokes <paramref name="onShowRequested"/> on a background thread whenever another launch signals.</summary>
    public void Listen(Action onShowRequested)
    {
        var thread = new Thread(() =>
        {
            var handles = new[] { _showEvent, _stop.Token.WaitHandle };
            while (WaitHandle.WaitAny(handles) == 0) onShowRequested();
        })
        { IsBackground = true, Name = "Kirinuki.SingleInstance" };
        thread.Start();
    }

    public void Dispose()
    {
        _stop.Cancel();
        _showEvent.Dispose();
        _mutex.ReleaseMutex();
        _mutex.Dispose();
    }
}
