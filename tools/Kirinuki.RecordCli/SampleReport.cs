using System.IO;
using Vortice.MediaFoundation;

namespace Kirinuki.RecordCli;

/// <summary>Counts the samples in an MP4 per stream, to see what a copy kept or lost.</summary>
internal static class SampleReport
{
    public static void Run(string path)
    {
        MediaFactory.MFStartup(false).CheckError();
        using var reader = MediaFactory.MFCreateSourceReaderFromURL(path, null);
        var counts = new Dictionary<int, (int Samples, long Bytes, long First, long Last, int KeyFrames)>();
        var finished = new HashSet<int>();

        while (finished.Count < 2)
        {
            var sample = reader.ReadSample(SourceReaderIndex.AnyStream, SourceReaderControlFlag.None,
                out var index, out var flags, out var timestamp);
            if (flags.HasFlag(SourceReaderFlag.EndOfStream)) finished.Add(index);
            if (sample is null)
            {
                if (finished.Count >= 1 && flags.HasFlag(SourceReaderFlag.EndOfStream)) continue;
                if (finished.Count > 0) break;
                continue;
            }
            using (sample)
            {
                var length = sample.TotalLength;
                var key = sample.GetUInt32(SampleAttributeKeys.CleanPoint, out var clean).Success && clean != 0;
                var current = counts.GetValueOrDefault(index, (0, 0, timestamp, timestamp, 0));
                counts[index] = (current.Samples + 1, current.Bytes + length,
                    current.Samples == 0 ? timestamp : current.First, timestamp, current.KeyFrames + (key ? 1 : 0));
            }
        }

        Console.WriteLine($"{Path.GetFileName(path)} ({new FileInfo(path).Length / 1024.0 / 1024:0.00}MB)");
        foreach (var (index, info) in counts.OrderBy(c => c.Key))
        {
            Console.WriteLine($"  stream {index}: samples={info.Samples} keyframes={info.KeyFrames} " +
                              $"bytes={info.Bytes / 1024.0 / 1024:0.00}MB " +
                              $"first={TimeSpan.FromTicks(info.First).TotalSeconds:0.00}s last={TimeSpan.FromTicks(info.Last).TotalSeconds:0.00}s");
        }
    }
}
