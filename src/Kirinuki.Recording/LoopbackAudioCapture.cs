using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Kirinuki.Recording;

/// <summary>
/// Records what the PC is playing (WASAPI loopback) as 16-bit PCM.
///
/// Loopback goes quiet when nothing is playing — no buffers at all — which would leave
/// holes in the audio track and drift it against the video. Gaps are therefore filled
/// with silence so the track always covers the full timeline.
/// </summary>
public sealed class LoopbackAudioCapture : IDisposable
{
    private const int MaxChannels = 2;

    private readonly WasapiLoopbackCapture _capture;
    private readonly int _sourceChannels;
    private readonly bool _sourceIsFloat;
    private readonly object _gate = new();
    private long _samplesWritten;
    private byte[] _silence = [];
    private bool _running;

    public LoopbackAudioCapture()
    {
        using var devices = new MMDeviceEnumerator();
        var device = devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Console);
        _capture = new WasapiLoopbackCapture(device);

        var source = _capture.WaveFormat;
        _sourceChannels = source.Channels;
        _sourceIsFloat = source.Encoding == WaveFormatEncoding.IeeeFloat;
        Format = new AudioFormatInfo(source.SampleRate, Math.Min(source.Channels, MaxChannels), AudioFormatInfo.Default.BitrateBps);

        _capture.DataAvailable += OnData;
    }

    public AudioFormatInfo Format { get; }

    /// <summary>Raised with 16-bit PCM and the position it belongs at on the recording timeline.</summary>
    public event Action<byte[], int, TimeSpan, TimeSpan>? DataAvailable;

    public void Start()
    {
        lock (_gate)
        {
            if (_running) return;
            _running = true;
            _samplesWritten = 0;
        }
        _capture.StartRecording();
    }

    /// <summary>
    /// Pads the track with silence up to <paramref name="upTo"/>. Call it regularly while
    /// recording so a silent stretch does not turn into a hole in the file.
    /// </summary>
    public void FillSilenceUpTo(TimeSpan upTo)
    {
        lock (_gate)
        {
            if (!_running) return;
            var target = (long)(upTo.TotalSeconds * Format.SampleRate);
            var missing = target - _samplesWritten;
            if (missing <= 0) return;

            var bytes = (int)missing * Format.Channels * 2;
            if (_silence.Length < bytes) _silence = new byte[bytes];
            Emit(_silence, bytes, (int)missing);
        }
    }

    private void OnData(object? sender, WaveInEventArgs e)
    {
        if (e.BytesRecorded == 0) return;
        lock (_gate)
        {
            if (!_running) return;
            var pcm = Convert(e.Buffer, e.BytesRecorded, out var frames);
            Emit(pcm, frames * Format.Channels * 2, frames);
        }
    }

    /// <summary>Caller holds the lock; keeps the timeline and the emitted samples in step.</summary>
    private void Emit(byte[] pcm, int byteCount, int frames)
    {
        var timestamp = TimeSpan.FromSeconds((double)_samplesWritten / Format.SampleRate);
        var duration = TimeSpan.FromSeconds((double)frames / Format.SampleRate);
        _samplesWritten += frames;
        DataAvailable?.Invoke(pcm, byteCount, timestamp, duration);
    }

    /// <summary>Converts the device's float (or PCM) buffer to 16-bit stereo.</summary>
    private byte[] Convert(byte[] buffer, int bytesRecorded, out int frames)
    {
        var bytesPerSourceSample = _sourceIsFloat ? 4 : 2;
        frames = bytesRecorded / (bytesPerSourceSample * _sourceChannels);
        var output = new byte[frames * Format.Channels * 2];
        var source = buffer.AsSpan(0, bytesRecorded);

        for (var frame = 0; frame < frames; frame++)
        {
            for (var channel = 0; channel < Format.Channels; channel++)
            {
                var index = (frame * _sourceChannels + channel) * bytesPerSourceSample;
                short value;
                if (_sourceIsFloat)
                {
                    var sample = BitConverter.ToSingle(source[index..]);
                    value = (short)(Math.Clamp(sample, -1f, 1f) * short.MaxValue);
                }
                else
                {
                    value = BitConverter.ToInt16(source[index..]);
                }
                var target = (frame * Format.Channels + channel) * 2;
                output[target] = (byte)value;
                output[target + 1] = (byte)(value >> 8);
            }
        }
        return output;
    }

    public void Stop()
    {
        lock (_gate)
        {
            if (!_running) return;
            _running = false;
        }
        _capture.StopRecording();
    }

    public void Dispose()
    {
        Stop();
        _capture.DataAvailable -= OnData;
        _capture.Dispose();
    }
}
