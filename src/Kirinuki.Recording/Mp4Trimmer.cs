using SharpGen.Runtime;
using Vortice.MediaFoundation;

namespace Kirinuki.Recording;

public sealed record TrimResult(string Path, TimeSpan ActualStart, TimeSpan Duration);

/// <summary>
/// Cuts a section out of an MP4 without re-encoding: samples are copied across as they
/// are, so a trim takes seconds instead of minutes. The cut therefore starts at the
/// keyframe at or before the requested point.
/// </summary>
public static class Mp4Trimmer
{
    public static TrimResult Trim(string sourcePath, string destinationPath, TimeSpan start, TimeSpan end, bool keepAudio)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(start, end);
        MediaFoundationRuntime.Startup();

        using var reader = MediaFactory.MFCreateSourceReaderFromURL(sourcePath, null);
        var (videoIndex, audioIndex) = Mp4Io.FindStreams(reader);
        if (videoIndex is null) throw new InvalidOperationException("映像が見つかりませんでした。");
        if (!keepAudio) audioIndex = null;

        reader.SetStreamSelection(SourceReaderIndex.AllStreams, false);
        reader.SetStreamSelection(videoIndex.Value, true);
        if (audioIndex is not null) reader.SetStreamSelection(audioIndex.Value, true);

        using var videoType = reader.GetNativeMediaType(videoIndex.Value, 0);
        using var audioType = audioIndex is null ? null : reader.GetNativeMediaType(audioIndex.Value, 0);

                using var writer = Mp4Io.CreatePassthroughWriter(destinationPath);

        var streams = new Dictionary<int, int>();
        var videoStream = writer.AddStream(videoType);
        writer.SetInputMediaType(videoStream, videoType, null);
        streams[videoIndex.Value] = videoStream;
        if (audioType is not null)
        {
            var audioStream = writer.AddStream(audioType);
            writer.SetInputMediaType(audioStream, audioType, null);
            streams[audioIndex!.Value] = audioStream;
        }

        writer.BeginWriting();

        // The file is scanned from the start rather than seeked: Media Foundation's seek on
        // these recordings lands back at zero, and reading compressed samples is cheap
        // because nothing is decoded. Samples since the last key frame are held so the clip
        // can begin at the key frame at or before the requested point.
        var pending = new List<(int Stream, IMFSample Sample, long Timestamp)>();
        var firstTimestamp = -1L;
        var lastEnd = 0L;
        var finished = new HashSet<int>();
        try
        {
            while (finished.Count < streams.Count)
            {
                var sample = reader.ReadSample(SourceReaderIndex.AnyStream, SourceReaderControlFlag.None,
                    out var streamIndex, out var flags, out var timestamp);
                if (flags.HasFlag(SourceReaderFlag.EndOfStream)) finished.Add(streamIndex);
                if (sample is null) continue;
                if (!streams.TryGetValue(streamIndex, out var target))
                {
                    sample.Dispose();
                    continue;
                }
                if (timestamp > end.Ticks)
                {
                    finished.Add(streamIndex);
                    sample.Dispose();
                    continue;
                }

                if (firstTimestamp < 0)
                {
                    if (timestamp < start.Ticks)
                    {
                        Hold(pending, streams, target, sample, timestamp, isVideo: target == videoStream);
                        continue;
                    }
                    // Start at the held key frame, or at this sample when there is none.
                    firstTimestamp = pending.Count > 0 ? pending[0].Timestamp : timestamp;
                    foreach (var held in pending) Write(writer, held.Stream, held.Sample, held.Timestamp - firstTimestamp, ref lastEnd);
                    pending.Clear();
                }

                Write(writer, target, sample, timestamp - firstTimestamp, ref lastEnd);
            }
        }
        finally
        {
            foreach (var held in pending) held.Sample.Dispose();
        }

        writer.Finalize();

        if (firstTimestamp < 0) throw new InvalidOperationException("切り出す範囲に映像がありませんでした。");
        return new TrimResult(destinationPath, TimeSpan.FromTicks(firstTimestamp), TimeSpan.FromTicks(lastEnd));
    }

    /// <summary>Keeps the samples needed to start the clip at a key frame.</summary>
    private static void Hold(List<(int Stream, IMFSample Sample, long Timestamp)> pending,
        Dictionary<int, int> streams, int target, IMFSample sample, long timestamp, bool isVideo)
    {
        if (isVideo && Mp4Io.IsKeyFrame(sample))
        {
            // A new key frame makes everything before it unnecessary.
            foreach (var held in pending) held.Sample.Dispose();
            pending.Clear();
        }
        else if (pending.Count == 0)
        {
            // Nothing to attach to yet: audio before the first key frame is dropped.
            sample.Dispose();
            return;
        }
        pending.Add((target, sample, timestamp));
    }

    private static void Write(IMFSinkWriter writer, int stream, IMFSample sample, long timestamp, ref long lastEnd)
    {
        using (sample)
        {
            var rebased = Math.Max(0, timestamp);
            sample.SampleTime = rebased;
            // The decode timestamp has to move with the presentation time: the MP4 sink
            // writes the clip length from it, and samples it reads as out of order are
            // quietly thrown away.
            if (sample.GetUInt64(SampleAttributeKeys.DecodeTimestamp, out _).Success)
            {
                sample.Set(SampleAttributeKeys.DecodeTimestamp, (ulong)rebased);
            }
            writer.WriteSample(stream, sample);
            lastEnd = Math.Max(lastEnd, rebased + Math.Max(0, sample.SampleDuration));
        }
    }

}
