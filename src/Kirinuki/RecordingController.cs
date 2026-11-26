using System.Diagnostics;
using System.Windows.Threading;
using Kirinuki.Core.Library;
using Kirinuki.Core.Settings;
using Kirinuki.Recording;
using Kirinuki.Shell;

namespace Kirinuki;

/// <summary>
/// Owns the manual screen recording: one at a time, started and stopped from the hotkey,
/// the tray or the main window.
/// </summary>
internal sealed class RecordingController : IDisposable
{
    private readonly Func<CaptureStore> _store;
    private readonly Func<RecordingSettings> _settings;
    private readonly Func<CaptureSession?> _sharedSession;
    private readonly DispatcherTimer _tick;
    private MonitorRecorder? _recorder;

    public RecordingController(Func<CaptureStore> store, Func<RecordingSettings> settings,
        Func<CaptureSession?>? sharedSession = null)
    {
        _store = store;
        _settings = settings;
        _sharedSession = sharedSession ?? (() => null);
        _tick = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(1) };
        _tick.Tick += (_, _) => Elapsed?.Invoke(this, RecordedFor);
    }

    public bool IsRecording => _recorder is not null;

    public TimeSpan RecordedFor => _started is { } started ? Stopwatch.GetElapsedTime(started) : TimeSpan.Zero;

    private long? _started;

    /// <summary>Raised when recording starts or stops, for tray and toolbar state.</summary>
    public event EventHandler? StateChanged;

    /// <summary>Raised every second while recording.</summary>
    public event EventHandler<TimeSpan>? Elapsed;

    /// <summary>Raised with the finished recording.</summary>
    public event EventHandler<CaptureItem>? Finished;

    /// <summary>Raised when recording could not start or ended badly.</summary>
    public event EventHandler<(string Title, string Message)>? Failed;

    public void Toggle()
    {
        if (IsRecording) Stop();
        else Start();
    }

    public void Start()
    {
        if (IsRecording) return;
        var settings = _settings();
        var monitor = MonitorList.Resolve(settings.MonitorDeviceName);
        string path;
        try
        {
            path = _store().NewVideoPath();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Error("recording folder unavailable", e);
            Failed?.Invoke(this, ("録画を開始できませんでした", "作業フォルダに書き込めません。設定を確認してください。"));
            return;
        }

        try
        {
            // While the always-on buffer runs, this recording joins its capture rather than
            // starting a second one of the same screen.
            var shared = _sharedSession();
            var recorder = shared is null
                ? new MonitorRecorder(monitor.Handle, path,
                    new RecordingOptions(settings.Quality, settings.Fps, settings.CaptureAudio))
                : new MonitorRecorder(shared, path);
            recorder.Start();
            _recorder = recorder;
            _started = Stopwatch.GetTimestamp();
            Log.Info($"recording started {monitor.DeviceName} {recorder.Format.Width}x{recorder.Format.Height}@{recorder.Format.Fps} " +
                     $"audio={recorder.HasAudio} shared={shared is not null} -> {path}");
            if (recorder.AudioError is { } audioError)
            {
                Log.Warn($"audio unavailable: {audioError.Message}");
                Failed?.Invoke(this, ("音声なしで録画します", "再生デバイスが見つかりませんでした。"));
            }
        }
        catch (Exception e)
        {
            Log.Error("recording failed to start", e);
            Failed?.Invoke(this, ("録画を開始できませんでした", e.Message));
            TryDelete(path);
            return;
        }

        _tick.Start();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Stop()
    {
        if (_recorder is not { } recorder) return;
        _recorder = null;
        _started = null;
        _tick.Stop();

        var path = recorder.Path;
        var frames = recorder.FramesWritten;
        var error = recorder.Error;
        try
        {
            recorder.Stop();
        }
        catch (Exception e)
        {
            Log.Error("recording failed to stop cleanly", e);
            error ??= e;
        }
        finally
        {
            recorder.Dispose();
            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        if (error is not null) Log.Error($"recording error ({frames} frames written)", error);

        if (frames == 0 || !File.Exists(path) || new FileInfo(path).Length == 0)
        {
            TryDelete(path);
            Failed?.Invoke(this, ("録画を保存できませんでした", error?.Message ?? "映像を取得できませんでした。"));
            return;
        }

        Log.Info($"recording saved {path} ({new FileInfo(path).Length / 1024 / 1024.0:0.0}MB, {frames} frames)");
        Finished?.Invoke(this, new CaptureItem(path, File.GetCreationTime(path)));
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
