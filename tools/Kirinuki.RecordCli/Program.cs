using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Kirinuki.Core.Recording;
using Kirinuki.Recording;

namespace Kirinuki.RecordCli;

/// <summary>Developer harness: records the primary monitor for a few seconds.</summary>
internal static partial class Program
{
    private const uint MonitorDefaultToPrimary = 1;

    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Length > 1 && args[0] == "keyframes")
        {
            KeyFrameReport.Run(Path.GetFullPath(args[1]), anyStream: false);
            KeyFrameReport.Run(Path.GetFullPath(args[1]), anyStream: true);
            return;
        }

        if (args.Length > 2 && args[0] == "seektest")
        {
            SeekTest.Run(Path.GetFullPath(args[1]), double.Parse(args[2]));
            return;
        }

        if (args.Length > 3 && args[0] == "trim")
        {
            var source = Path.GetFullPath(args[1]);
            var destination = Path.ChangeExtension(source, ".trim.mp4");
            var keepAudio = args.Length < 5 || args[4] != "mute";
            var result = Mp4Trimmer.Trim(source, destination,
                TimeSpan.FromSeconds(double.Parse(args[2])), TimeSpan.FromSeconds(double.Parse(args[3])), keepAudio);
            Console.WriteLine($"trimmed start={result.ActualStart.TotalSeconds:0.00}s duration={result.Duration.TotalSeconds:0.00}s");
            if (Mp4Probe.TryRead(destination) is { } info)
            {
                Console.WriteLine($"probe {info.Width}x{info.Height} {info.Duration.TotalSeconds:0.0}s audio={info.HasAudio} " +
                                  $"size={new FileInfo(destination).Length / 1024.0 / 1024:0.00}MB");
            }
            return;
        }

        if (args.Length > 1 && args[0] == "thumb")
        {
            var source = Path.GetFullPath(args[1]);
            var thumb = Kirinuki.Recording.Mp4Thumbnail.TryExtract(source);
            Console.WriteLine(thumb is null ? "thumbnail FAILED" : $"thumbnail {thumb.PixelWidth}x{thumb.PixelHeight}");
            if (thumb is not null)
            {
                var png = Path.ChangeExtension(source, ".thumb.png");
                Kirinuki.Core.Library.CaptureStore.WritePng(thumb, png);
                Console.WriteLine($"wrote {png} ({new FileInfo(png).Length / 1024}KB)");
            }
            return;
        }

        if (args.Length > 2 && args[0] == "rewrite")
        {
            RewriteRun.Run(args);
            return;
        }

        if (args.Length > 2 && args[0] == "concat")
        {
            var log = new List<string>();
            var output = Path.GetFullPath(args[1]);
            var inputs = args.Skip(2).Select(Path.GetFullPath).ToList();
            var joined = Mp4Concat.Join(inputs, output, keepAudio: true, log);
            foreach (var line in log) Console.WriteLine(line);
            Console.WriteLine($"joined {inputs.Count} files -> {joined.Duration.TotalSeconds:0.00}s");
            SampleReport.Run(output);
            return;
        }

        if (args.Length > 1 && args[0] == "samples")
        {
            SampleReport.Run(Path.GetFullPath(args[1]));
            return;
        }

        if (args.Length > 4 && args[0] == "replay")
        {
            Replay.Run(MonitorFromPoint(new NativePoint(0, 0), MonitorDefaultToPrimary), args);
            return;
        }

        if (args.Length > 1 && args[0] == "analyze")
        {
            AudioAnalyzer.Report(Path.GetFullPath(args[1]));
            return;
        }

        var path = Path.GetFullPath(args.Length > 0 ? args[0] : "record-test.mp4");
        var seconds = args.Length > 1 ? double.Parse(args[1]) : 5;
        var quality = args.Length > 2 ? Enum.Parse<VideoQuality>(args[2], true) : VideoQuality.Standard;

        var monitor = MonitorFromPoint(new NativePoint(0, 0), MonitorDefaultToPrimary);
        Console.WriteLine($"monitor=0x{monitor:X} out={path} seconds={seconds} quality={quality}");

        var watch = Stopwatch.StartNew();
        using var recorder = new MonitorRecorder(monitor, path, new RecordingOptions(quality, Fps: 30, CaptureAudio: true));
        Console.WriteLine($"format={recorder.Format.Width}x{recorder.Format.Height} @{recorder.Format.Fps} " +
                          $"{recorder.Format.BitrateBps / 1_000_000.0:0.0}Mbps audio={recorder.HasAudio} codecApi={recorder.HasCodecApi} setup={watch.ElapsedMilliseconds}ms");
        var arrivals = 0;
        recorder.FrameArrived += () => Interlocked.Increment(ref arrivals);
        recorder.Start();
        Thread.Sleep(TimeSpan.FromSeconds(seconds));
        recorder.Stop();

        if (recorder.Error is { } error) Console.WriteLine($"ERROR {error.GetType().Name}: {error.Message} :: {error.StackTrace}");
        var size = new FileInfo(path).Length / 1024.0 / 1024;
        if (Mp4Probe.TryRead(path) is { } probe) Console.WriteLine($"probe {probe.Width}x{probe.Height} {probe.Duration.TotalSeconds:0.0}s audio={probe.HasAudio}");
        else Console.WriteLine("probe FAILED (file not readable)");
        Console.WriteLine($"done arrivals={arrivals} frames={recorder.FramesWritten} duration={recorder.Duration.TotalSeconds:0.0}s " +
                          $"size={size:0.00}MB elapsed={watch.Elapsed.TotalSeconds:0.0}s");
    }

    [LibraryImport("user32.dll")]
    private static partial IntPtr MonitorFromPoint(NativePoint point, uint flags);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint(int x, int y)
    {
        public int X = x, Y = y;
    }
}
