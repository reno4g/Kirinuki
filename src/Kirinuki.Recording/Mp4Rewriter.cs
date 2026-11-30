using Kirinuki.Core.Recording;
using SharpGen.Runtime;
using Vortice.MediaFoundation;

namespace Kirinuki.Recording;

/// <summary>
/// What to hide, what part of the picture to keep, and which stretch of time to keep.
/// Areas are in the source video's own pixels.
/// </summary>
public sealed record RewriteRequest(
    IReadOnlyList<FrameArea> Mosaics, FrameArea? Crop, TimeSpan Start, TimeSpan End, bool KeepAudio)
{
    public TimeSpan Length => End - Start;

    /// <summary>Whether the picture itself changes, which is what makes a rewrite necessary.</summary>
    public bool ChangesPixels => Mosaics.Count > 0 || Crop is not null;
}

/// <summary>
/// The one path that changes the picture itself: hiding areas, cutting the frame down, or
/// both. Every frame has to be decoded and encoded again, so it takes a while and can be
/// cancelled. In exchange the clip starts exactly where it was asked to, with no snapping
/// to a key frame.
/// </summary>
public static unsafe class Mp4Rewriter
{
    public static TrimResult Apply(string sourcePath, string destinationPath, RewriteRequest request,
        IProgress<double>? progress = null, CancellationToken cancel = default)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(request.Start, request.End);
        if (!request.ChangesPixels) throw new ArgumentException("書き直す内容がありません。", nameof(request));
        MediaFoundationRuntime.Startup();

        using var readerAttributes = MediaFactory.MFCreateAttributes(1);
        // Lets the reader hand over plain video frames whatever the file holds.
        readerAttributes.Set(SourceReaderAttributeKeys.EnableAdvancedVideoProcessing, 1u);
        using var reader = MediaFactory.MFCreateSourceReaderFromURL(sourcePath, readerAttributes);

        var (videoIndex, audioIndex) = Mp4Io.FindStreams(reader);
        if (videoIndex is null) throw new InvalidOperationException("映像が見つかりませんでした。");
        if (!request.KeepAudio) audioIndex = null;

        reader.SetStreamSelection(SourceReaderIndex.AllStreams, false);
        reader.SetStreamSelection(videoIndex.Value, true);
        if (audioIndex is not null) reader.SetStreamSelection(audioIndex.Value, true);

        var (width, height, fps, sourceBitrate) = ReadVideoInfo(reader, videoIndex.Value);
        RequestDecodedVideo(reader, videoIndex.Value, width, height);
        if (audioIndex is not null) RequestDecodedAudio(reader, audioIndex.Value);

        var crop = request.Crop?.Clamp(width, height);
        if (crop is { IsEmpty: true }) crop = null;
        var output = crop is { } kept ? (Width: kept.Width, Height: kept.Height) : (Width: width, Height: height);

        using var writer = CreateWriter(destinationPath, reader, videoIndex.Value, audioIndex,
            output, fps, sourceBitrate, width * height, out var videoStream, out var audioStream);

        var block = Nv12Frame.BlockFor(width);
        var areas = request.Mosaics.Select(a => a.Clamp(width, height)).Where(a => !a.IsEmpty).ToList();
        var start = request.Start.Ticks;
        var end = request.End.Ticks;
        var streams = new Dictionary<int, int> { [videoIndex.Value] = videoStream };
        if (audioIndex is not null && audioStream is not null) streams[audioIndex.Value] = audioStream.Value;

        var finished = new HashSet<int>();
        var lastEnd = 0L;
        var frames = 0;
        var reported = -1;

        while (finished.Count < streams.Count)
        {
            cancel.ThrowIfCancellationRequested();
            var sample = reader.ReadSample(SourceReaderIndex.AnyStream, SourceReaderControlFlag.None,
                out var streamIndex, out var flags, out var timestamp);
            if (flags.HasFlag(SourceReaderFlag.EndOfStream)) finished.Add(streamIndex);
            if (sample is null) continue;
            using (sample)
            {
                if (!streams.TryGetValue(streamIndex, out var target)) continue;
                if (timestamp >= end)
                {
                    finished.Add(streamIndex);
                    continue;
                }
                if (timestamp < start) continue;

                var isVideo = target == videoStream;
                var write = sample;
                if (isVideo)
                {
                    write = PrepareFrame(sample, width, height, areas, block, crop);
                    frames++;
                    var percent = (int)((timestamp - start) * 100 / Math.Max(1, end - start));
                    if (percent != reported)
                    {
                        reported = percent;
                        progress?.Report(Math.Clamp(percent / 100.0, 0, 1));
                    }
                }

                var rebased = timestamp - start;
                write.SampleTime = rebased;
                if (write.GetUInt64(SampleAttributeKeys.DecodeTimestamp, out _).Success)
                {
                    write.Set(SampleAttributeKeys.DecodeTimestamp, (ulong)rebased);
                }
                writer.WriteSample(target, write);
                if (!ReferenceEquals(write, sample)) write.Dispose();
                if (isVideo) lastEnd = Math.Max(lastEnd, rebased + Math.Max(0, sample.SampleDuration));
            }
        }

        if (frames == 0) throw new InvalidOperationException("切り出す範囲に映像がありませんでした。");
        writer.Finalize();
        progress?.Report(1);
        return new TrimResult(destinationPath, request.Start, TimeSpan.FromTicks(lastEnd));
    }

    /// <summary>
    /// Hides the areas in the decoded frame and, when the picture is being cut down,
    /// copies the kept part into a frame of its own. Returns what to hand the encoder:
    /// the sample that came in, unless it was cropped.
    /// </summary>
    private static IMFSample PrepareFrame(IMFSample sample, int width, int height,
        IReadOnlyList<FrameArea> areas, int block, FrameArea? crop)
    {
        if (areas.Count == 0 && crop is null) return sample;
        using var buffer = sample.ConvertToContiguousBuffer();
        using var buffer2D = buffer.QueryInterfaceOrNull<IMF2DBuffer>();

        IntPtr data;
        int stride;
        if (buffer2D is not null)
        {
            buffer2D.Lock2D(out data, out var pitch);
            stride = Math.Abs(pitch);
        }
        else
        {
            buffer.Lock(out data, out _, out _);
            stride = width;
        }

        try
        {
            var frame = new Span<byte>((void*)data, stride * height * 3 / 2);
            if (areas.Count > 0) Nv12Frame.Mosaic(frame, width, height, stride, areas, block);
            return crop is { } kept ? CropFrame(sample, frame, height, stride, kept) : sample;
        }
        finally
        {
            if (buffer2D is not null) buffer2D.Unlock2D();
            else buffer.Unlock();
        }
    }

    /// <summary>Copies the kept part of the frame into a new, packed sample of that size.</summary>
    private static IMFSample CropFrame(IMFSample source, ReadOnlySpan<byte> frame, int height, int stride, FrameArea crop)
    {
        var length = crop.Width * crop.Height * 3 / 2;
        using var buffer = MediaFactory.MFCreateMemoryBuffer(length);
        buffer.Lock(out var destination, out _, out _);
        try
        {
            Nv12Frame.Crop(frame, height, stride, crop, new Span<byte>((void*)destination, length), crop.Width);
        }
        finally
        {
            buffer.Unlock();
        }
        buffer.CurrentLength = length;

        var cropped = MediaFactory.MFCreateSample();
        cropped.AddBuffer(buffer);
        cropped.SampleTime = source.SampleTime;
        cropped.SampleDuration = source.SampleDuration;
        return cropped;
    }

    private static (int Width, int Height, int Fps, int Bitrate) ReadVideoInfo(IMFSourceReader reader, int videoIndex)
    {
        using var type = reader.GetNativeMediaType(videoIndex, 0);
        type.GetUInt64(MediaTypeAttributeKeys.FrameSize, out var frameSize).CheckError();
        var width = (int)(frameSize >> 32);
        var height = (int)(frameSize & 0xFFFFFFFF);

        var fps = 30;
        if (type.GetUInt64(MediaTypeAttributeKeys.FrameRate, out var frameRate).Success)
        {
            var numerator = (double)(frameRate >> 32);
            var denominator = (double)(frameRate & 0xFFFFFFFF);
            if (denominator > 0) fps = Math.Clamp((int)Math.Round(numerator / denominator), 1, 240);
        }

        var bitrate = type.GetUInt32(MediaTypeAttributeKeys.AvgBitrate, out var average).Success ? (int)average : 0;
        return (width, height, fps, bitrate);
    }

    /// <summary>Asks the reader to decode into NV12, the format the encoder takes.</summary>
    private static void RequestDecodedVideo(IMFSourceReader reader, int videoIndex, int width, int height)
    {
        using var type = MediaFactory.MFCreateMediaType();
        type.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
        type.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.NV12);
        type.Set(MediaTypeAttributeKeys.FrameSize, Pack(width, height));
        reader.SetCurrentMediaType(videoIndex, type);
    }

    private static void RequestDecodedAudio(IMFSourceReader reader, int audioIndex)
    {
        using var type = MediaFactory.MFCreateMediaType();
        type.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Audio);
        type.Set(MediaTypeAttributeKeys.Subtype, AudioFormatGuids.Pcm);
        reader.SetCurrentMediaType(audioIndex, type);
    }

    private static IMFSinkWriter CreateWriter(string destinationPath, IMFSourceReader reader, int videoIndex,
        int? audioIndex, (int Width, int Height) output, int fps, int sourceBitrate, int sourcePixels,
        out int videoStream, out int? audioStream)
    {
        var (width, height) = output;
        // Keep the original's bitrate for the part of the picture that is kept, but never
        // less than a fresh standard recording of that size would use.
        var shareOfSource = (long)sourceBitrate * width * height / Math.Max(1, sourcePixels);
        var floor = VideoFormatPlanner.Plan(width, height, VideoQuality.Standard, fps).BitrateBps;
        var bitrate = (int)Math.Clamp(Math.Max(shareOfSource, floor),
            VideoFormatPlanner.MinBitrate, VideoFormatPlanner.MaxBitrate);

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destinationPath))!);
        using var attributes = MediaFactory.MFCreateAttributes(2);
        attributes.Set(SinkWriterAttributeKeys.ReadwriteEnableHardwareTransforms, 1u);
        attributes.Set(SinkWriterAttributeKeys.DisableThrottling, 1u);
        var writer = MediaFactory.MFCreateSinkWriterFromURL(destinationPath, null, attributes);

        using var videoOut = MediaFactory.MFCreateMediaType();
        videoOut.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
        videoOut.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.H264);
        videoOut.Set(MediaTypeAttributeKeys.AvgBitrate, (uint)bitrate);
        videoOut.Set(MediaTypeAttributeKeys.InterlaceMode, 2u);
        videoOut.Set(MediaTypeAttributeKeys.FrameSize, Pack(width, height));
        videoOut.Set(MediaTypeAttributeKeys.FrameRate, Pack(fps, 1));
        videoOut.Set(MediaTypeAttributeKeys.PixelAspectRatio, Pack(1, 1));
        videoOut.Set(MediaTypeAttributeKeys.MaxKeyframeSpacing, (uint)fps);
        videoStream = writer.AddStream(videoOut);

        // Without a crop the decoder's own frames go straight in, with whatever line
        // padding they carry. A cropped frame is built here, packed and at the new size.
        using var videoIn = reader.GetCurrentMediaType(videoIndex);
        videoIn.GetUInt64(MediaTypeAttributeKeys.FrameSize, out var decodedSize);
        var cropping = (int)(decodedSize >> 32) != width || (int)(decodedSize & 0xFFFFFFFF) != height;
        if (!cropping)
        {
            writer.SetInputMediaType(videoStream, videoIn, null);
        }
        else
        {
            using var cropped = MediaFactory.MFCreateMediaType();
            cropped.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
            cropped.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.NV12);
            cropped.Set(MediaTypeAttributeKeys.InterlaceMode, 2u);
            cropped.Set(MediaTypeAttributeKeys.FrameSize, Pack(width, height));
            cropped.Set(MediaTypeAttributeKeys.FrameRate, Pack(fps, 1));
            cropped.Set(MediaTypeAttributeKeys.PixelAspectRatio, Pack(1, 1));
            cropped.Set(MediaTypeAttributeKeys.DefaultStride, (uint)width);
            writer.SetInputMediaType(videoStream, cropped, null);
        }

        audioStream = null;
        if (audioIndex is not null)
        {
            using var audioIn = reader.GetCurrentMediaType(audioIndex.Value);
            audioIn.GetUInt32(MediaTypeAttributeKeys.AudioSamplesPerSecond, out var sampleRate).CheckError();
            audioIn.GetUInt32(MediaTypeAttributeKeys.AudioNumChannels, out var channels).CheckError();

            using var audioOut = MediaFactory.MFCreateMediaType();
            audioOut.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Audio);
            audioOut.Set(MediaTypeAttributeKeys.Subtype, AudioFormatGuids.Aac);
            audioOut.Set(MediaTypeAttributeKeys.AudioBitsPerSample, 16u);
            audioOut.Set(MediaTypeAttributeKeys.AudioSamplesPerSecond, sampleRate);
            audioOut.Set(MediaTypeAttributeKeys.AudioNumChannels, channels);
            audioOut.Set(MediaTypeAttributeKeys.AudioAvgBytesPerSecond, (uint)(AudioFormatInfo.Default.BitrateBps / 8));
            audioOut.Set(MediaTypeAttributeKeys.AacPayloadType, 0u);
            audioStream = writer.AddStream(audioOut);
            writer.SetInputMediaType(audioStream.Value, audioIn, null);
        }

        writer.BeginWriting();
        return writer;
    }

    private static ulong Pack(int high, int low) => ((ulong)(uint)high << 32) | (uint)low;
}
