using VideoFormat = Kirinuki.Core.Recording.VideoFormat;
using SharpGen.Runtime;
using Vortice.Direct3D11;
using Vortice.MediaFoundation;

namespace Kirinuki.Recording;

public sealed record AudioFormatInfo(int SampleRate, int Channels, int BitrateBps)
{
    public static AudioFormatInfo Default { get; } = new(48000, 2, 160_000);

    public int BytesPerSecond => SampleRate * Channels * 2;
}

/// <summary>
/// Writes H.264 video (and optional AAC audio) into an MP4 through the Media Foundation
/// sink writer. Frames stay on the GPU: the D3D texture is wrapped as a DXGI buffer, and
/// the writer's own converter feeds the hardware encoder, scaling when the sizes differ.
/// </summary>
public sealed unsafe class VideoEncoder : IDisposable
{
    private const int KeyFrameIntervalSeconds = 1;
    private const uint InterlaceModeProgressive = 2;

    private static readonly Guid ID3D11Texture2DGuid = typeof(ID3D11Texture2D).GUID;

    private readonly IMFSinkWriter _writer;
    private readonly IMFDXGIDeviceManager? _deviceManager;
    private readonly int _videoStream;
    private readonly int? _audioStream;
    private readonly object _gate = new();
    private IntPtr _codecApi;
    private long _lastVideoTicks = -1;
    private long _lastKeyFrameTicks = long.MinValue;
    private bool _finished;

    public VideoEncoder(string path, int sourceWidth, int sourceHeight, VideoFormat format, ID3D11Device device, AudioFormatInfo? audio = null)
    {
        MediaFoundationRuntime.Startup();
        Format = format;
        Path = path;

        var attributes = MediaFactory.MFCreateAttributes(4);
        attributes.Set(SinkWriterAttributeKeys.ReadwriteEnableHardwareTransforms, 1u);
        attributes.Set(SinkWriterAttributeKeys.DisableThrottling, 1u);
        _deviceManager = CreateDeviceManager(device);
        if (_deviceManager is not null) attributes.Set(SinkWriterAttributeKeys.D3DManager, _deviceManager);

        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!);
        _writer = MediaFactory.MFCreateSinkWriterFromURL(path, null, attributes);

        _videoStream = AddVideoStream(sourceWidth, sourceHeight, format);
        if (audio is { } audioFormat) _audioStream = AddAudioStream(audioFormat);
        _writer.BeginWriting();
        ConfigureEncoder(format);
    }

    /// <summary>
    /// Asks the encoder for a key frame every second. Key frames are what seeking and
    /// trimming can land on, and the frame-count setting on the media type is not enough:
    /// a still screen produces very few frames, so key frames are also forced by elapsed
    /// time in <see cref="WriteFrame"/>.
    /// </summary>
    private void ConfigureEncoder(VideoFormat format)
    {
        try
        {
            _codecApi = _writer.GetServiceForStream(_videoStream, Guid.Empty, ICodecApiIid);
            Interop.TrySetCodecValue(_codecApi, CodecApiGopSize, (uint)(format.Fps * KeyFrameIntervalSeconds));
        }
        catch (SharpGenException)
        {
            _codecApi = IntPtr.Zero;
        }
    }

    private static readonly Guid ICodecApiIid = new("901db4c7-31ce-41a2-85dc-8fa0bf41b8da");
    private static readonly Guid CodecApiGopSize = new("95f31b26-95a4-41aa-9303-246a7fc6eef1");
    private static readonly Guid CodecApiForceKeyFrame = new("398c1b98-8353-475a-9ef2-8f265d260345");

    public VideoFormat Format { get; }
    public string Path { get; }
    public bool HasAudio => _audioStream is not null;

    /// <summary>Whether the encoder exposed the controls used to force key frames.</summary>
    public bool HasCodecApi => _codecApi != IntPtr.Zero;

    private static IMFDXGIDeviceManager? CreateDeviceManager(ID3D11Device device)
    {
        try
        {
            var manager = MediaFactory.MFCreateDXGIDeviceManager();
            manager.ResetDevice(device).CheckError();
            return manager;
        }
        catch (SharpGenException)
        {
            // Without a device manager the writer still works, just through system memory.
            return null;
        }
    }

    private int AddVideoStream(int sourceWidth, int sourceHeight, VideoFormat format)
    {
        var output = MediaFactory.MFCreateMediaType();
        output.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
        output.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.H264);
        output.Set(MediaTypeAttributeKeys.AvgBitrate, (uint)format.BitrateBps);
        output.Set(MediaTypeAttributeKeys.InterlaceMode, InterlaceModeProgressive);
        output.Set(MediaTypeAttributeKeys.FrameSize, Pack(format.Width, format.Height));
        output.Set(MediaTypeAttributeKeys.FrameRate, Pack(format.Fps, 1));
        output.Set(MediaTypeAttributeKeys.PixelAspectRatio, Pack(1, 1));
        output.Set(MediaTypeAttributeKeys.MaxKeyframeSpacing, (uint)(format.Fps * KeyFrameIntervalSeconds));
        var stream = _writer.AddStream(output);

        var input = MediaFactory.MFCreateMediaType();
        input.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
        input.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.Argb32);
        input.Set(MediaTypeAttributeKeys.InterlaceMode, InterlaceModeProgressive);
        input.Set(MediaTypeAttributeKeys.AllSamplesIndependent, 1u);
        input.Set(MediaTypeAttributeKeys.FrameSize, Pack(sourceWidth, sourceHeight));
        input.Set(MediaTypeAttributeKeys.FrameRate, Pack(format.Fps, 1));
        input.Set(MediaTypeAttributeKeys.PixelAspectRatio, Pack(1, 1));
        _writer.SetInputMediaType(stream, input, null);
        return stream;
    }

    private int AddAudioStream(AudioFormatInfo audio)
    {
        var output = MediaFactory.MFCreateMediaType();
        output.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Audio);
        output.Set(MediaTypeAttributeKeys.Subtype, AudioFormatGuids.Aac);
        output.Set(MediaTypeAttributeKeys.AudioBitsPerSample, 16u);
        output.Set(MediaTypeAttributeKeys.AudioSamplesPerSecond, (uint)audio.SampleRate);
        output.Set(MediaTypeAttributeKeys.AudioNumChannels, (uint)audio.Channels);
        output.Set(MediaTypeAttributeKeys.AudioAvgBytesPerSecond, (uint)(audio.BitrateBps / 8));
        output.Set(MediaTypeAttributeKeys.AacPayloadType, 0u);
        var stream = _writer.AddStream(output);

        var input = MediaFactory.MFCreateMediaType();
        input.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Audio);
        input.Set(MediaTypeAttributeKeys.Subtype, AudioFormatGuids.Pcm);
        input.Set(MediaTypeAttributeKeys.AudioBitsPerSample, 16u);
        input.Set(MediaTypeAttributeKeys.AudioSamplesPerSecond, (uint)audio.SampleRate);
        input.Set(MediaTypeAttributeKeys.AudioNumChannels, (uint)audio.Channels);
        input.Set(MediaTypeAttributeKeys.AudioBlockAlignment, (uint)(audio.Channels * 2));
        input.Set(MediaTypeAttributeKeys.AudioAvgBytesPerSecond, (uint)audio.BytesPerSecond);
        _writer.SetInputMediaType(stream, input, null);
        return stream;
    }

    /// <summary>Media Foundation stores size and ratio attributes as two packed 32-bit halves.</summary>
    private static ulong Pack(int high, int low) => ((ulong)(uint)high << 32) | (uint)low;

    /// <summary>Encodes one frame. Timestamps that do not move forward are dropped.</summary>
    public void WriteFrame(ID3D11Texture2D texture, TimeSpan timestamp, TimeSpan duration)
    {
        lock (_gate)
        {
            if (_finished || timestamp.Ticks <= _lastVideoTicks) return;

            // Force a key frame once a second of recorded time has passed, so the clip can
            // be cut or seeked near any point even when the screen barely changes.
            if (timestamp.Ticks - _lastKeyFrameTicks >= TimeSpan.TicksPerSecond * KeyFrameIntervalSeconds)
            {
                if (Interop.TrySetCodecValue(_codecApi, CodecApiForceKeyFrame, 1)) _lastKeyFrameTicks = timestamp.Ticks;
            }
            using var buffer = MediaFactory.MFCreateDXGISurfaceBuffer(ID3D11Texture2DGuid, texture, 0, false);
            // A fresh DXGI buffer reports length 0; without a length the writer rejects the sample.
            using (var buffer2D = buffer.QueryInterface<IMF2DBuffer>())
            {
                buffer.CurrentLength = buffer2D.ContiguousLength;
            }
            using var sample = MediaFactory.MFCreateSample();
            sample.AddBuffer(buffer);
            sample.SampleTime = timestamp.Ticks;
            sample.SampleDuration = Math.Max(duration.Ticks, TimeSpan.TicksPerMillisecond);
            _writer.WriteSample(_videoStream, sample);
            _lastVideoTicks = timestamp.Ticks;
        }
    }

    /// <summary>Encodes 16-bit PCM audio captured alongside the video.</summary>
    public void WriteAudio(ReadOnlySpan<byte> pcm, TimeSpan timestamp, TimeSpan duration)
    {
        if (_audioStream is not { } stream || pcm.IsEmpty) return;
        lock (_gate)
        {
            if (_finished) return;
            using var buffer = MediaFactory.MFCreateMemoryBuffer(pcm.Length);
            buffer.Lock(out var destination, out _, out _);
            pcm.CopyTo(new Span<byte>((void*)destination, pcm.Length));
            buffer.Unlock();
            buffer.CurrentLength = pcm.Length;

            using var sample = MediaFactory.MFCreateSample();
            sample.AddBuffer(buffer);
            sample.SampleTime = timestamp.Ticks;
            sample.SampleDuration = duration.Ticks;
            _writer.WriteSample(stream, sample);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_finished) return;
            _finished = true;
        }
        try
        {
            _writer.Finalize();
        }
        catch (SharpGenException)
        {
            // Finalize can fail if nothing was written; the file is closed either way.
        }
        _writer.Dispose();
        _deviceManager?.Dispose();
    }
}
