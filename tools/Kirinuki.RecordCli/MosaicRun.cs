using System.Diagnostics;
using System.IO;
using Kirinuki.Core.Recording;
using Kirinuki.Recording;

namespace Kirinuki.RecordCli;

/// <summary>Developer harness: blocks out an area of a recording and reports the result.</summary>
internal static class MosaicRun
{
    /// <summary>mosaic &lt;file&gt; &lt;x&gt; &lt;y&gt; &lt;w&gt; &lt;h&gt; [startSec endSec] [mute]</summary>
    public static void Run(string[] args)
    {
        var source = Path.GetFullPath(args[1]);
        var area = new MosaicArea(int.Parse(args[2]), int.Parse(args[3]), int.Parse(args[4]), int.Parse(args[5]));
        var info = Mp4Probe.TryRead(source) ?? throw new InvalidOperationException("読めませんでした。");
        var start = args.Length > 7 ? TimeSpan.FromSeconds(double.Parse(args[6])) : TimeSpan.Zero;
        var end = args.Length > 7 ? TimeSpan.FromSeconds(double.Parse(args[7])) : info.Duration;
        var keepAudio = !args.Contains("mute");
        var destination = Path.ChangeExtension(source, ".mosaic.mp4");

        Console.WriteLine($"source {info.Width}x{info.Height} {info.Duration.TotalSeconds:0.0}s audio={info.HasAudio} " +
                          $"area={area} range={start.TotalSeconds:0.0}-{end.TotalSeconds:0.0}s audio={keepAudio}");

        var watch = Stopwatch.StartNew();
        var progress = new Progress<double>(p =>
        {
            if ((int)(p * 100) % 25 == 0) Console.WriteLine($"  {p * 100:0}% ({watch.Elapsed.TotalSeconds:0.0}s)");
        });
        var result = Mp4Mosaic.Apply(source, destination, new MosaicRequest([area], start, end, keepAudio), progress);

        Console.WriteLine($"done in {watch.Elapsed.TotalSeconds:0.0}s -> {result.Duration.TotalSeconds:0.0}s");
        if (Mp4Probe.TryRead(destination) is { } probe)
        {
            Console.WriteLine($"  probe {probe.Width}x{probe.Height} {probe.Duration.TotalSeconds:0.0}s audio={probe.HasAudio} " +
                              $"size={new FileInfo(destination).Length / 1024.0 / 1024:0.00}MB");
        }
        SampleReport.Run(destination);

        // A still from the middle, to look at the result.
        var thumb = Mp4Thumbnail.TryExtract(destination, TimeSpan.FromSeconds(Math.Min(2, result.Duration.TotalSeconds / 2)));
        if (thumb is not null)
        {
            var png = Path.ChangeExtension(destination, ".png");
            Kirinuki.Core.Library.CaptureStore.WritePng(thumb, png);
            Console.WriteLine($"  still {png}");
        }
    }
}
