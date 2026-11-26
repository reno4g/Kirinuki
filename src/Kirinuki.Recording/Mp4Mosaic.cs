using Kirinuki.Core.Recording;
using SharpGen.Runtime;
using Vortice.MediaFoundation;

namespace Kirinuki.Recording;

/// <summary>What to hide, and which part of the video to keep.</summary>
public sealed record MosaicRequest(IReadOnlyList<MosaicArea> Areas, TimeSpan Start, TimeSpan End, bool KeepAudio)
{
    public TimeSpan Length => End - Start;
}

/// <summary>
/// Blocks out fixed areas for the whole clip. Unlike a plain trim this has to decode and
/// encode every frame, because the pixels themselves change — so it takes a while and can
/// be cancelled. In exchange the clip starts exactly where it was asked to, with no
/// snapping to a key frame.
/// </summary>
public static unsafe class Mp4Mosaic
{
    public static TrimResult Apply(string sourcePath, string destinationPath, MosaicRequest request,
        IProgress<double>? progress = null, CancellationToken cancel = default)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(request.Start, request.End);
        if (request.Areas.Count == 0) throw new ArgumentException("モザイクの範囲がありません。", nameof(request));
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

        using var writer = CreateWriter(destinationPath, reader, videoIndex.Value, audioIndex,
            width, height, fps, sourceBitrate, out var videoStream, out var audioStream);

        var block = Nv12Mosaic.BlockFor(width);
        var areas = request.Areas.Select(a => a.Clamp(width, height)).Where(a => !a.IsEmpty).ToList();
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
                if (isVideo)
                {
                    HideAreas(sample, width, height, areas, block);
                    frames++;
                    var percent = (int)((timestamp - start) * 100 / Math.Max(1, end - start));
                    if (percent != reported)
                    {
                        reported = percent;
                        progress?.Report(Math.Clamp(percent / 100.0, 0, 1));
                    }
                }

                var rebased = timestamp - start;
                sample.SampleTime = rebased;
                if (sample.GetUInt64(SampleAttributeKeys.DecodeTimestamp, out _).Success)
                {
                    sample.Set(SampleAttributeKeys.DecodeTimestamp, (ulong)rebased);
                }
                writer.WriteSample(target, sample);
                if (isVideo) lastEnd = Math.Max(lastEnd, rebased + Math.Max(0, sample.SampleDuration));
            }
        }

        if (frames == 0) throw new InvalidOperationException("切り出す範囲に映像がありませんでした。");
        writer.Finalize();
        progress?.Report(1);
        return new TrimResult(destinationPath, request.Start, TimeSpan.FromTicks(lastEnd));
    }

    /// <summary>Applies the mosaic to the decoded frame, in place.</summary>
    private static void HideAreas(IMFSample sample, int width, int height, IReadOnlyList<MosaicArea> areas, int block)
    {
        if (areas.Count == 0) return;
        using var buffer = sample.ConvertToContiguousBuffer();
        using var buffer2D = buffer.QueryInterfaceOrNull<IMF2DBuffer>();

        if (buffer2D is not null)
        {
            buffer2D.Lock2D(out var scanline0, out var pitch);
            try
            {
                var length = Math.Abs(pitch) * height * 3 / 2;
                Nv12Mosaic.Apply(new Span<byte>((void*)scanline0, length), width, height, Math.Abs(pitch), areas, block);
            }
            finally
            {
                buffer2D.Unlock2D();
            }
            return;
        }

        buffer.Lock(out var data, out _, out var currentLength);
        try
        {
            Nv12Mosaic.Apply(new Span<byte>((void*)data, currentLength), width, height, width, areas, block);
        }
        finally
        {
            buffer.Unlock();
        }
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
        // Re-encoding at less than the original would show; the planner sets a sane floor.
        var floor = VideoFormatPlanner.Plan(width, height, VideoQuality.Standard, fps).BitrateBps;
        return (width, height, fps, Math.Clamp(Math.Max(bitrate, floor), VideoFormatPlanner.MinBitrate, VideoFormatPlanner.MaxBitrate));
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
        int? audioIndex, int width, int height, int fps, int bitrate, out int videoStream, out int? audioStream)
    {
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

        using var videoIn = reader.GetCurrentMediaType(videoIndex);
        writer.SetInputMediaType(videoStream, videoIn, null);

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
