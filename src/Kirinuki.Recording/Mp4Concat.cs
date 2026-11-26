using Vortice.MediaFoundation;

namespace Kirinuki.Recording;

/// <summary>
/// Joins MP4s that came out of the same encoder into one file without re-encoding, which
/// is how the always-on buffer turns its segments into a single recording in a second or
/// two. Each file keeps its own timeline, so the samples are shifted as they are copied.
/// </summary>
public static class Mp4Concat
{
    public static TrimResult Join(IReadOnlyList<string> sources, string destinationPath, bool keepAudio,
        IList<string>? log = null)
    {
        if (sources.Count == 0) throw new ArgumentException("つなげる動画がありません。", nameof(sources));
        MediaFoundationRuntime.Startup();

        IMFSinkWriter? writer = null;
        var videoStream = -1;
        int? audioStream = null;
        long offset = 0;
        var total = 0L;
        // Per output stream, the last timestamp written: both tracks have to keep moving
        // forward, and a segment boundary can overlap by a few milliseconds of audio.
        var lastWritten = new Dictionary<int, long>();

        try
        {
            foreach (var source in sources)
            {
                using var reader = MediaFactory.MFCreateSourceReaderFromURL(source, null);
                var (videoIndex, audioIndex) = Mp4Io.FindStreams(reader);
                if (videoIndex is null) continue;
                if (!keepAudio) audioIndex = null;

                reader.SetStreamSelection(SourceReaderIndex.AllStreams, false);
                reader.SetStreamSelection(videoIndex.Value, true);
                if (audioIndex is not null) reader.SetStreamSelection(audioIndex.Value, true);

                if (writer is null)
                {
                    // The first file decides the format; the rest came from the same encoder.
                    using var videoType = reader.GetNativeMediaType(videoIndex.Value, 0);
                    using var audioType = audioIndex is null ? null : reader.GetNativeMediaType(audioIndex.Value, 0);
                    writer = Mp4Io.CreatePassthroughWriter(destinationPath);
                    videoStream = writer.AddStream(videoType);
                    writer.SetInputMediaType(videoStream, videoType, null);
                    if (audioType is not null)
                    {
                        audioStream = writer.AddStream(audioType);
                        writer.SetInputMediaType(audioStream.Value, audioType, null);
                    }
                    writer.BeginWriting();
                }

                var streams = new Dictionary<int, int> { [videoIndex.Value] = videoStream };
                if (audioIndex is not null && audioStream is not null) streams[audioIndex.Value] = audioStream.Value;

                var videoEnd = offset;
                var finished = new HashSet<int>();
                var written = 0;
                var dropped = 0;
                var skipped = 0;
                while (finished.Count < streams.Count)
                {
                    var sample = reader.ReadSample(SourceReaderIndex.AnyStream, SourceReaderControlFlag.None,
                        out var streamIndex, out var flags, out var timestamp);
                    if (flags.HasFlag(SourceReaderFlag.EndOfStream)) finished.Add(streamIndex);
                    if (sample is null) continue;
                    using (sample)
                    {
                        if (!streams.TryGetValue(streamIndex, out var target))
                        {
                            skipped++;
                            continue;
                        }
                        var shifted = timestamp + offset;
                        if (lastWritten.TryGetValue(target, out var last) && shifted <= last)
                        {
                            dropped++;
                            continue;
                        }
                        written++;

                        sample.SampleTime = shifted;
                        // A sample also carries the decode timestamp from its own file. The
                        // MP4 sink orders by that one, so it has to move along with the
                        // presentation time or the samples are quietly thrown away.
                        if (sample.GetUInt64(SampleAttributeKeys.DecodeTimestamp, out _).Success)
                        {
                            sample.Set(SampleAttributeKeys.DecodeTimestamp, (ulong)shifted);
                        }
                        writer.WriteSample(target, sample);
                        lastWritten[target] = shifted;
                        var end = shifted + Math.Max(0, sample.SampleDuration);
                        if (target == videoStream) videoEnd = Math.Max(videoEnd, end);
                        total = Math.Max(total, end);
                    }
                }

                // The next file starts where this one's video ended: frames are paced, so
                // following the video keeps the sound in step across the whole clip.
                offset = Math.Max(offset, videoEnd);
                log?.Add($"{Path.GetFileName(source)} video={videoIndex} audio={audioIndex?.ToString() ?? "-"} " +
                    $"written={written} dropped={dropped} skipped={skipped} end={TimeSpan.FromTicks(offset).TotalSeconds:0.00}s");
            }

            if (writer is null) throw new InvalidOperationException("映像が見つかりませんでした。");
            writer.Finalize();
        }
        finally
        {
            writer?.Dispose();
        }

        return new TrimResult(destinationPath, TimeSpan.Zero, TimeSpan.FromTicks(total));
    }
}
