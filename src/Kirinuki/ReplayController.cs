using System.Diagnostics;
using System.Windows.Threading;
using Kirinuki.Core.Library;
using Kirinuki.Core.Settings;
using Kirinuki.Recording;
using Kirinuki.Shell;

namespace Kirinuki;

/// <summary>
/// Owns the always-on recording: it keeps capturing in the background, throws away
/// anything older than the configured window, and saves the last stretch on request.
/// </summary>
internal sealed class ReplayController : IDisposable
{
    private readonly Func<CaptureStore> _store;
    private readonly Func<RecordingSettings> _settings;
    private readonly DispatcherTimer _tick;
    private ReplayRecorder? _recorder;
    private bool _saving;

    public ReplayController(Func<CaptureStore> store, Func<RecordingSettings> settings)
    {
        _store = store;
        _settings = settings;
        _tick = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
        _tick.Tick += (_, _) => Buffered?.Invoke(this, BufferedFor);
    }

    public bool IsRunning => _recorder is not null;

    /// <summary>How far back the buffer currently reaches.</summary>
    public TimeSpan BufferedFor => _recorder?.Buffered ?? TimeSpan.Zero;

    /// <summary>The live capture, so a manual recording can share it instead of starting its own.</summary>
    public CaptureSession? Session => _recorder?.Session;

    /// <summary>Raised when the buffer starts or stops.</summary>
    public event EventHandler? StateChanged;

    /// <summary>Raised every couple of seconds while buffering.</summary>
    public event EventHandler<TimeSpan>? Buffered;

    /// <summary>Raised with the saved recording.</summary>
    public event EventHandler<CaptureItem>? Saved;

    public event EventHandler<(string Title, string Message)>? Failed;

    public void Toggle()
    {
        if (IsRunning) Stop();
        else Start();
    }

    public void Start()
    {
        if (IsRunning) return;
        var settings = _settings();
        var folder = settings.Replay.FolderOrDefault;
        var monitor = MonitorList.Resolve(settings.MonitorDeviceName);
        try
        {
            var recorder = new ReplayRecorder(monitor.Handle,
                new ReplayOptions(new RecordingOptions(settings.Quality, settings.Fps, settings.CaptureAudio),
                    folder, settings.Replay.Retention));
            recorder.Failed += OnRecorderFailed;
            recorder.Start();
            _recorder = recorder;
            Log.Info($"replay started {monitor.DeviceName} {recorder.Session.Format.Width}x{recorder.Session.Format.Height}" +
                     $"@{recorder.Session.Format.Fps} audio={recorder.Session.HasAudio} keep={settings.Replay.Minutes}min -> {folder}");
        }
        catch (Exception e)
        {
            Log.Error($"replay failed to start: {folder}", e);
            Failed?.Invoke(this, ("常時録画を開始できませんでした", e.Message));
            return;
        }
        _tick.Start();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Stop()
    {
        if (_recorder is not { } recorder) return;
        _recorder = null;
        _tick.Stop();
        recorder.Failed -= OnRecorderFailed;
        try
        {
            recorder.Dispose();
        }
        catch (Exception e)
        {
            Log.Error("replay failed to stop cleanly", e);
        }
        Log.Info("replay stopped");
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Applies a changed window length without interrupting the buffer.</summary>
    public void ApplyRetention(TimeSpan retention)
    {
        if (_recorder is { } recorder) recorder.Retention = retention;
    }

    /// <summary>
    /// Saves the last configured minutes into the work folder. Joining the segments takes
    /// well under a second, but it still runs off the UI thread so nothing freezes.
    /// </summary>
    public async Task SaveAsync()
    {
        if (_recorder is not { } recorder)
        {
            Failed?.Invoke(this, ("常時録画はオフです", "トレイのメニューか設定から常時録画を開始してください。"));
            return;
        }
        if (_saving) return;
        _saving = true;
        try
        {
            var window = _settings().Replay.Retention;
            var buffered = recorder.Buffered;
            string path;
            try
            {
                path = _store().NewVideoPath();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log.Error("replay save folder unavailable", e);
                Failed?.Invoke(this, ("保存できませんでした", "作業フォルダに書き込めません。設定を確認してください。"));
                return;
            }

            var watch = Stopwatch.StartNew();
            try
            {
                var result = await Task.Run(() => recorder.Save(window, path)).ConfigureAwait(true);
                Log.Info($"replay saved {path} ({result.Duration.TotalSeconds:0.0}s of {buffered.TotalSeconds:0.0}s " +
                         $"buffered, {new FileInfo(path).Length / 1024 / 1024.0:0.0}MB, {watch.ElapsedMilliseconds}ms)");
                Saved?.Invoke(this, new CaptureItem(path, File.GetCreationTime(path)));
            }
            catch (Exception e)
            {
                Log.Error("replay save failed", e);
                TryDelete(path);
                Failed?.Invoke(this, ("保存できませんでした", e.Message));
            }
        }
        finally
        {
            _saving = false;
        }
    }

    private void OnRecorderFailed(string message)
    {
        // Raised from a timer thread while the buffer gives up; come back to the UI thread.
        _tick.Dispatcher.InvokeAsync(() =>
        {
            Log.Warn($"replay: {message}");
            Stop();
            Failed?.Invoke(this, ("常時録画を止めました", message));
        });
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    public void Dispose()
    {
        _tick.Stop();
        _recorder?.Dispose();
        _recorder = null;
    }
}
