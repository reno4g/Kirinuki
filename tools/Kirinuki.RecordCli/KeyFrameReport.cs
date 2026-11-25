using Vortice.MediaFoundation;

namespace Kirinuki.RecordCli;

/// <summary>Lists where the key frames are, which is what seeking and trimming land on.</summary>
internal static class KeyFrameReport
{
    public static void Run(string path, bool anyStream)
    {
        MediaFactory.MFStartup(false).CheckError();
        using var reader = MediaFactory.MFCreateSourceReaderFromURL(path, null);
        reader.SetStreamSelection(SourceReaderIndex.AllStreams, false);
        reader.SetStreamSelection(SourceReaderIndex.FirstVideoStream, true);
        if (anyStream)
        {
            try
            {
                reader.SetStreamSelection(SourceReaderIndex.FirstAudioStream, true);
            }
            catch (SharpGen.Runtime.SharpGenException)
            {
            }
        }

        var keyFrames = new List<double>();
        var videoSamples = 0;
        var missingAttribute = 0;
        while (true)
        {
            using var sample = reader.ReadSample(anyStream ? SourceReaderIndex.AnyStream : SourceReaderIndex.FirstVideoStream,
                SourceReaderControlFlag.None, out var streamIndex, out var flags, out var timestamp);
            if (flags.HasFlag(SourceReaderFlag.EndOfStream) && sample is null) break;
            if (sample is null) continue;
            if (anyStream && streamIndex != 1) continue; // video stream index in our files
            videoSamples++;
            var result = sample.GetUInt32(SampleAttributeKeys.CleanPoint, out var cleanPoint);
            if (result.Failure) cleanPoint = 0;
            if (result.Failure) missingAttribute++;
            if (cleanPoint != 0) keyFrames.Add(TimeSpan.FromTicks(timestamp).TotalSeconds);
        }
        Console.WriteLine($"[{(anyStream ? "any" : "video-only")}] videoSamples={videoSamples} keyframes={keyFrames.Count} " +
                          $"attributeMissing={missingAttribute}");
        Console.WriteLine("  at " + string.Join(", ", keyFrames.Take(10).Select(k => $"{k:0.00}s")));
    }
}
