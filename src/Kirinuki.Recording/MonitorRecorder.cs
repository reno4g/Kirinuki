using Kirinuki.Core.Recording;
using VideoFormat = Kirinuki.Core.Recording.VideoFormat;

namespace Kirinuki.Recording;

/// <summary>
/// One recording in progress: capture of a monitor piped into an encoder. Frames are
/// encoded on the capture thread, which keeps them in order without an extra queue.
/// </summary>
public sealed class MonitorRecorder : IDisposable
{
    private readonly MonitorCapture _capture;
    private readonly VideoEncoder _encoder;
    private readonly TimeSpan _frameInterval;
    private readonly object _gate = new();
    private TimeSpan _lastTimestamp = TimeSpan.MinValue;
    private bool _stopped;

    public MonitorRecorder(IntPtr monitor, string path, VideoQuality quality, int fps, AudioFormatInfo? audio = null)
    {
        _capture = new MonitorCapture(monitor);
        Format = VideoFormatPlanner.Plan(_capture.Width, _capture.Height, quality, fps);
        _frameInterval = TimeSpan.FromSeconds(1.0 / fps);
        _encoder = new VideoEncoder(path, _capture.Width, _capture.Height, Format, _capture.Device, audio);
        _capture.FrameArrived += OnFrame;
        Path = path;
    }

    public VideoFormat Format { get; }
    public string Path { get; }
    public TimeSpan Duration { get; private set; }
    public int FramesWritten { get; private set; }

    /// <summary>Diagnostics: raised for every frame the capture delivers, before throttling.</summary>
    public event Action? FrameArrived;

    public void Start() => _capture.Start();

    private void OnFrame(CapturedFrame frame)
    {
        FrameArrived?.Invoke();
        using (frame)
        {
            lock (_gate)
            {
                if (_stopped) return;
                // Capture fires on every screen change; keep it to the target frame rate.
                if (_lastTimestamp != TimeSpan.MinValue && frame.Timestamp - _lastTimestamp < _frameInterval) return;
                var duration = _lastTimestamp == TimeSpan.MinValue ? _frameInterval : frame.Timestamp - _lastTimestamp;
                try
                {
                    _encoder.WriteFrame(frame.Texture, frame.Timestamp, duration);
                }
                catch (Exception e)
                {
                    // This runs on a WinRT callback thread, which swallows exceptions; keep
                    // the first one so the caller can report why a recording came out empty.
                    Error ??= e;
                    return;
                }
                _lastTimestamp = frame.Timestamp;
                Duration = frame.Timestamp;
                FramesWritten++;
            }
        }
    }

    /// <summary>First failure seen while encoding, or null.</summary>
    public Exception? Error { get; private set; }

    public void WriteAudio(ReadOnlySpan<byte> pcm, TimeSpan timestamp, TimeSpan duration) =>
        _encoder.WriteAudio(pcm, timestamp, duration);

    /// <summary>Stops capturing and closes the file. Returns the written path.</summary>
    public string Stop()
    {
        lock (_gate)
        {
            if (_stopped) return Path;
            _stopped = true;
        }
        _capture.FrameArrived -= OnFrame;
        _capture.Dispose();
        _encoder.Dispose();
        return Path;
    }

    public void Dispose() => Stop();
}
