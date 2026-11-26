using System.Diagnostics;
using Kirinuki.Core.Recording;
using Vortice.Direct3D11;
using VideoFormat = Kirinuki.Core.Recording.VideoFormat;

namespace Kirinuki.Recording;

public sealed record RecordingOptions(VideoQuality Quality, int Fps, bool CaptureAudio)
{
    public static RecordingOptions Default { get; } = new(VideoQuality.Standard, 30, true);
}

/// <summary>Something that turns the captured frames into a file.</summary>
public interface IFrameSink
{
    /// <summary>Called once when the sink joins, with the session time it joined at.</summary>
    void Attached(TimeSpan sessionTime);

    void WriteFrame(ID3D11Texture2D texture, TimeSpan sessionTime, TimeSpan duration);

    void WriteAudio(ReadOnlySpan<byte> pcm, TimeSpan sessionTime, TimeSpan duration);
}

/// <summary>
/// One live capture of a monitor plus the sound the PC is playing, fanned out to any number
/// of sinks. Sharing it is what lets a manual recording and the always-on buffer run at the
/// same time without capturing or encoding the same frames twice.
/// </summary>
public sealed class CaptureSession : IDisposable
{
    /// <summary>How often the audio track is topped up with silence while nothing plays.</summary>
    private static readonly TimeSpan SilenceInterval = TimeSpan.FromMilliseconds(200);

    private readonly MonitorCapture _capture;
    private readonly LoopbackAudioCapture? _audio;
    private readonly Timer? _silenceTimer;
    private readonly object _gate = new();
    private readonly Stopwatch _elapsed = new();
    private readonly List<IFrameSink> _sinks = [];
    private CapturedFrame? _latest;
    private Task? _pacing;
    private bool _started;
    private bool _stopped;

    public CaptureSession(IntPtr monitor, RecordingOptions options)
    {
        _capture = new MonitorCapture(monitor);
        Format = VideoFormatPlanner.Plan(_capture.Width, _capture.Height, options.Quality, options.Fps);
        FrameInterval = TimeSpan.FromSeconds(1.0 / options.Fps);

        if (options.CaptureAudio)
        {
            try
            {
                _audio = new LoopbackAudioCapture();
            }
            catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException)
            {
                // No playback device: keep recording, just without sound.
                AudioError = e;
            }
        }

        _capture.FrameArrived += OnFrame;
        if (_audio is not null)
        {
            _audio.DataAvailable += OnAudio;
            _silenceTimer = new Timer(_ => TopUpSilence(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
    }

    public VideoFormat Format { get; }
    public TimeSpan FrameInterval { get; }
    public int SourceWidth => _capture.Width;
    public int SourceHeight => _capture.Height;
    public ID3D11Device Device => _capture.Device;
    public AudioFormatInfo? AudioFormat => _audio?.Format;
    public bool HasAudio => _audio is not null;

    /// <summary>Set when audio was asked for but could not be started.</summary>
    public Exception? AudioError { get; }

    public TimeSpan Elapsed => _elapsed.Elapsed;

    public int SinkCount
    {
        get { lock (_gate) return _sinks.Count; }
    }

    /// <summary>Diagnostics: raised for every frame the capture delivers, before pacing.</summary>
    public event Action? FrameArrived;

    public void Start()
    {
        lock (_gate)
        {
            if (_started || _stopped) return;
            _started = true;
        }
        _elapsed.Restart();
        _audio?.Start();
        _silenceTimer?.Change(SilenceInterval, SilenceInterval);
        _capture.Start();
        _pacing = Task.Run(PaceFramesAsync);
    }

    public void Add(IFrameSink sink)
    {
        lock (_gate)
        {
            if (_stopped) return;
            sink.Attached(_elapsed.Elapsed);
            _sinks.Add(sink);
        }
    }

    /// <summary>
    /// Takes a sink out, after one last frame so its file ends at this moment rather than
    /// at the last time the screen happened to change.
    /// </summary>
    public void Remove(IFrameSink sink)
    {
        lock (_gate)
        {
            if (!_sinks.Remove(sink) || _stopped) return;
            WriteLatest(sink);
        }
    }

    /// <summary>Swaps one sink for another at the same instant, leaving no gap in between.</summary>
    public void Replace(IFrameSink outgoing, IFrameSink incoming)
    {
        lock (_gate)
        {
            Remove(outgoing);
            Add(incoming);
        }
    }

    /// <summary>Capture only reports changes; the newest frame is kept for the pacing loop.</summary>
    private void OnFrame(CapturedFrame frame)
    {
        FrameArrived?.Invoke();
        lock (_gate)
        {
            if (_stopped)
            {
                frame.Dispose();
                return;
            }
            _latest?.Dispose();
            _latest = frame;
        }
    }

    /// <summary>
    /// Feeds the sinks at a steady frame rate, repeating the last frame while the screen
    /// is still. A constant rate is what makes key frames land about once a second, which
    /// is what seeking and trimming need; still frames cost almost nothing to encode.
    /// </summary>
    private async Task PaceFramesAsync()
    {
        using var timer = new PeriodicTimer(FrameInterval);
        while (await timer.WaitForNextTickAsync().ConfigureAwait(false))
        {
            lock (_gate)
            {
                if (_stopped) return;
                foreach (var sink in _sinks) WriteLatest(sink);
            }
        }
    }

    /// <summary>Caller holds the lock.</summary>
    private void WriteLatest(IFrameSink sink)
    {
        if (_latest is not { } frame) return;
        sink.WriteFrame(frame.Texture, _elapsed.Elapsed, FrameInterval);
    }

    private void OnAudio(byte[] pcm, int count, TimeSpan timestamp, TimeSpan duration)
    {
        lock (_gate)
        {
            if (_stopped) return;
            foreach (var sink in _sinks) sink.WriteAudio(pcm.AsSpan(0, count), timestamp, duration);
        }
    }

    private void TopUpSilence()
    {
        if (_stopped) return;
        _audio?.FillSilenceUpTo(_elapsed.Elapsed - SilenceInterval);
    }

    /// <summary>Stops capturing. Sinks are not closed; their owners do that.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_stopped) return;
            // One final frame so files end at the moment capture stopped.
            foreach (var sink in _sinks) WriteLatest(sink);
            _sinks.Clear();
            _stopped = true;
        }
        _pacing?.Wait(TimeSpan.FromSeconds(2));
        _silenceTimer?.Dispose();
        _latest?.Dispose();
        _latest = null;
        _capture.FrameArrived -= OnFrame;
        _capture.Dispose();
        if (_audio is not null)
        {
            _audio.DataAvailable -= OnAudio;
            _audio.Dispose();
        }
    }
}

/// <summary>Writes one MP4 for as long as it stays attached to a session.</summary>
public sealed class EncoderSink : IFrameSink, IDisposable
{
    private readonly VideoEncoder _encoder;
    private TimeSpan _start;

    public EncoderSink(CaptureSession session, string path)
    {
        Path = path;
        _encoder = new VideoEncoder(path, session.SourceWidth, session.SourceHeight, session.Format,
            session.Device, session.AudioFormat);
    }

    public string Path { get; }

    /// <summary>Session time this file started at.</summary>
    public TimeSpan StartedAt => _start;

    /// <summary>Length of the file written so far.</summary>
    public TimeSpan Duration { get; private set; }

    public int FramesWritten { get; private set; }

    public bool HasCodecApi => _encoder.HasCodecApi;

    /// <summary>First failure seen while encoding, or null.</summary>
    public Exception? Error { get; private set; }

    public void Attached(TimeSpan sessionTime) => _start = sessionTime;

    public void WriteFrame(ID3D11Texture2D texture, TimeSpan sessionTime, TimeSpan duration)
    {
        var timestamp = sessionTime - _start;
        if (timestamp < TimeSpan.Zero) timestamp = TimeSpan.Zero;
        try
        {
            _encoder.WriteFrame(texture, timestamp, duration);
        }
        catch (Exception e)
        {
            // Runs off the UI thread, where an exception would be swallowed; keep the first
            // one so the caller can report why a recording came out empty.
            Error ??= e;
            return;
        }
        Duration = timestamp + duration;
        FramesWritten++;
    }

    public void WriteAudio(ReadOnlySpan<byte> pcm, TimeSpan sessionTime, TimeSpan duration)
    {
        var timestamp = sessionTime - _start;
        // Audio from before this file started belongs to the previous one.
        if (timestamp < TimeSpan.Zero) return;
        try
        {
            _encoder.WriteAudio(pcm, timestamp, duration);
        }
        catch (Exception e)
        {
            Error ??= e;
        }
    }

    /// <summary>Finalizes the MP4. Detach from the session first.</summary>
    public void Dispose() => _encoder.Dispose();
}
