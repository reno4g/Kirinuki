using Vortice.MediaFoundation;

namespace Kirinuki.RecordCli;

/// <summary>Checks whether seeking actually moves the read position.</summary>
internal static class SeekTest
{
    public static void Run(string path, double seconds)
    {
        MediaFactory.MFStartup(false).CheckError();
        using var reader = MediaFactory.MFCreateSourceReaderFromURL(path, null);
        reader.SetStreamSelection(SourceReaderIndex.AllStreams, false);
        reader.SetStreamSelection(SourceReaderIndex.FirstVideoStream, true);

        using (var before = reader.ReadSample(SourceReaderIndex.FirstVideoStream, SourceReaderControlFlag.None, out var i0, out _, out var t0))
        {
            Console.WriteLine($"first sample: stream={i0} t={TimeSpan.FromTicks(t0).TotalSeconds:0.000}s");
        }

        Kirinuki.Recording.InteropAccess.Seek(reader, TimeSpan.FromSeconds(seconds));
        using var after = reader.ReadSample(SourceReaderIndex.FirstVideoStream, SourceReaderControlFlag.None, out var i1, out _, out var t1);
        Console.WriteLine($"after seek to {seconds}s: stream={i1} t={TimeSpan.FromTicks(t1).TotalSeconds:0.000}s");
    }
}
