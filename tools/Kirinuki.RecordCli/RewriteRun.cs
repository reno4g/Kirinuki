using System.Diagnostics;
using System.IO;
using Kirinuki.Core.Recording;
using Kirinuki.Recording;

namespace Kirinuki.RecordCli;

/// <summary>
/// Developer harness for the rewrite path: hides areas, cuts the picture down, or both,
/// and reports what came out.
/// </summary>
internal static class RewriteRun
{
    /// <summary>rewrite &lt;file&gt; [mosaic x y w h] [crop x y w h] [range startSec endSec] [mute]</summary>
    public static void Run(string[] args)
    {
        var source = Path.GetFullPath(args[1]);
        var info = Mp4Probe.TryRead(source) ?? throw new InvalidOperationException("読めませんでした。");

        var mosaics = new List<FrameArea>();
        FrameArea? crop = null;
        var start = TimeSpan.Zero;
        var end = info.Duration;
        for (var i = 2; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "mosaic":
                    mosaics.Add(Area(args, i + 1));
                    i += 4;
                    break;
                case "crop":
                    crop = Area(args, i + 1);
                    i += 4;
                    break;
                case "range":
                    start = TimeSpan.FromSeconds(double.Parse(args[i + 1]));
                    end = TimeSpan.FromSeconds(double.Parse(args[i + 2]));
                    i += 2;
                    break;
            }
        }
        var keepAudio = !args.Contains("mute");
        var destination = Path.ChangeExtension(source, ".rewrite.mp4");

        Console.WriteLine($"source {info.Width}x{info.Height} {info.Duration.TotalSeconds:0.0}s audio={info.HasAudio}");
        Console.WriteLine($"mosaics={mosaics.Count} crop={crop?.ToString() ?? "none"} " +
                          $"range={start.TotalSeconds:0.0}-{end.TotalSeconds:0.0}s audio={keepAudio}");

        var watch = Stopwatch.StartNew();
        var progress = new Progress<double>(p =>
        {
            if ((int)(p * 100) % 25 == 0) Console.WriteLine($"  {p * 100:0}% ({watch.Elapsed.TotalSeconds:0.0}s)");
        });
        var result = Mp4Rewriter.Apply(source, destination,
            new RewriteRequest(mosaics, crop, start, end, keepAudio), progress);

        Console.WriteLine($"done in {watch.Elapsed.TotalSeconds:0.0}s -> {result.Duration.TotalSeconds:0.0}s");
        if (Mp4Probe.TryRead(destination) is { } probe)
        {
            Console.WriteLine($"  probe {probe.Width}x{probe.Height} {probe.Duration.TotalSeconds:0.0}s audio={probe.HasAudio} " +
                              $"size={new FileInfo(destination).Length / 1024.0 / 1024:0.00}MB");
        }
        SampleReport.Run(destination);

        var thumb = Mp4Thumbnail.TryExtract(destination, TimeSpan.FromSeconds(Math.Min(2, result.Duration.TotalSeconds / 2)));
        if (thumb is not null)
        {
            var png = Path.ChangeExtension(destination, ".png");
            Kirinuki.Core.Library.CaptureStore.WritePng(thumb, png);
            Console.WriteLine($"  still {png}");
        }
    }

    private static FrameArea Area(string[] args, int at) =>
        new(int.Parse(args[at]), int.Parse(args[at + 1]), int.Parse(args[at + 2]), int.Parse(args[at + 3]));
}
