using VideoFormat = Kirinuki.Core.Recording.VideoFormat;

namespace Kirinuki.Recording;

/// <summary>
/// One manual recording: a capture session with a single MP4 attached to it. The session
/// can be shared with the always-on buffer, in which case this recording joins the capture
/// that is already running instead of starting a second one.
/// </summary>
public sealed class MonitorRecorder : IDisposable
{
    private readonly CaptureSession _session;
    private readonly bool _ownsSession;
    private readonly EncoderSink _sink;
    private bool _stopped;

    public MonitorRecorder(IntPtr monitor, string path, RecordingOptions options)
        : this(new CaptureSession(monitor, options), path, ownsSession: true)
    {
    }

    /// <summary>Records from a session that is already capturing, and leaves it running.</summary>
    public MonitorRecorder(CaptureSession session, string path)
        : this(session, path, ownsSession: false)
    {
    }

    private MonitorRecorder(CaptureSession session, string path, bool ownsSession)
    {
        _session = session;
        _ownsSession = ownsSession;
        try
        {
            _sink = new EncoderSink(session, path);
        }
        catch
        {
            if (ownsSession) session.Dispose();
            throw;
        }
        Path = path;
    }

    public VideoFormat Format => _session.Format;
    public string Path { get; }
    public TimeSpan Duration => _sink.Duration;
    public int FramesWritten => _sink.FramesWritten;
    public bool HasAudio => _session.HasAudio;
    public bool HasCodecApi => _sink.HasCodecApi;

    /// <summary>First failure seen while encoding, or null.</summary>
    public Exception? Error => _sink.Error;

    /// <summary>Set when audio was asked for but could not be started.</summary>
    public Exception? AudioError => _session.AudioError;

    /// <summary>Diagnostics: raised for every frame the capture delivers, before pacing.</summary>
    public event Action? FrameArrived
    {
        add => _session.FrameArrived += value;
        remove => _session.FrameArrived -= value;
    }

    public void Start()
    {
        _session.Add(_sink);
        // A shared session is already running; starting it again does nothing.
        _session.Start();
    }

    /// <summary>Stops recording and closes the file. Returns the written path.</summary>
    public string Stop()
    {
        if (_stopped) return Path;
        _stopped = true;
        _session.Remove(_sink);
        if (_ownsSession) _session.Dispose();
        _sink.Dispose();
        return Path;
    }

    public void Dispose() => Stop();
}
