using System.Diagnostics;
using Kirinuki.Core.Recording;
using VideoFormat = Kirinuki.Core.Recording.VideoFormat;

namespace Kirinuki.Recording;

public sealed record RecordingOptions(VideoQuality Quality, int Fps, bool CaptureAudio)
{
    public static RecordingOptions Default { get; } = new(VideoQuality.Standard, 30, true);
}

/// <summary>
/// One recording in progress: a monitor's capture piped into an encoder, with the PC's
/// audio alongside it. Frames are encoded on the capture thread, which keeps them in order
/// without an extra queue.
/// </summary>
public sealed class MonitorRecorder : IDisposable
{
    /// <summary>How often the audio track is topped up with silence while nothing plays.</summary>
    private static readonly TimeSpan SilenceInterval = TimeSpan.FromMilliseconds(200);

    private readonly MonitorCapture _capture;
    private readonly VideoEncoder _encoder;
    private readonly LoopbackAudioCapture? _audio;
    private readonly Timer? _silenceTimer;
    private readonly TimeSpan _frameInterval;
    private readonly object _gate = new();
    private readonly Stopwatch _elapsed = new();
    private CapturedFrame? _latest;
    private Task? _pacing;
    private bool _stopped;

    public MonitorRecorder(IntPtr monitor, string path, RecordingOptions options)
    {
        _capture = new MonitorCapture(monitor);
        Format = VideoFormatPlanner.Plan(_capture.Width, _capture.Height, options.Quality, options.Fps);
        _frameInterval = TimeSpan.FromSeconds(1.0 / options.Fps);
        Path = path;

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

        _encoder = new VideoEncoder(path, _capture.Width, _capture.Height, Format, _capture.Device, _audio?.Format);
        _capture.FrameArrived += OnFrame;
        if (_audio is not null)
        {
            _audio.DataAvailable += OnAudio;
            _silenceTimer = new Timer(_ => TopUpSilence(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
    }

    public VideoFormat Format { get; }
    public string Path { get; }
    public TimeSpan Duration { get; private set; }
    public int FramesWritten { get; private set; }
    public bool HasAudio => _audio is not null;
    public bool HasCodecApi => _encoder.HasCodecApi;

    /// <summary>First failure seen while encoding, or null.</summary>
    public Exception? Error { get; private set; }

    /// <summary>Set when audio was asked for but could not be started.</summary>
    public Exception? AudioError { get; private set; }

    /// <summary>Diagnostics: raised for every frame the capture delivers, before throttling.</summary>
    public event Action? FrameArrived;

    public void Start()
    {
        _elapsed.Restart();
        _audio?.Start();
        _silenceTimer?.Change(SilenceInterval, SilenceInterval);
        _capture.Start();
        _pacing = Task.Run(PaceFramesAsync);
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
    /// Feeds the encoder at a steady frame rate, repeating the last frame while the screen
    /// is still. A constant rate is what makes key frames land about once a second, which
    /// is what seeking and trimming need; still frames cost almost nothing to encode.
    /// </summary>
    private async Task PaceFramesAsync()
    {
        using var timer = new PeriodicTimer(_frameInterval);
        while (await timer.WaitForNextTickAsync().ConfigureAwait(false))
        {
            lock (_gate)
            {
                if (_stopped) return;
                WriteLatest();
            }
        }
    }

    /// <summary>Caller holds the lock.</summary>
    private void WriteLatest()
    {
        if (_latest is not { } frame) return;
        var timestamp = _elapsed.Elapsed;
        try
        {
            _encoder.WriteFrame(frame.Texture, timestamp, _frameInterval);
        }
        catch (Exception e)
        {
            // Runs off the UI thread, where an exception would be swallowed; keep the first
            // one so the caller can report why a recording came out empty.
            Error ??= e;
            return;
        }
        Duration = timestamp + _frameInterval;
        FramesWritten++;
    }

    private void OnAudio(byte[] pcm, int count, TimeSpan timestamp, TimeSpan duration)
    {
        lock (_gate)
        {
            if (_stopped) return;
            try
            {
                _encoder.WriteAudio(pcm.AsSpan(0, count), timestamp, duration);
            }
            catch (Exception e)
            {
                Error ??= e;
            }
        }
    }

    private void TopUpSilence()
    {
        if (_stopped) return;
        _audio?.FillSilenceUpTo(_elapsed.Elapsed - SilenceInterval);
    }

    /// <summary>Stops capturing and closes the file. Returns the written path.</summary>
    public string Stop()
    {
        lock (_gate)
        {
            if (_stopped) return Path;
            // One final frame so the file ends at the moment the user pressed stop.
            WriteLatest();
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
        _encoder.Dispose();
        return Path;
    }

    public void Dispose() => Stop();
}
