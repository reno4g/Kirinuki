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
                          $"{recorder.Format.BitrateBps / 1_000_000.0:0.0}Mbps audio={recorder.HasAudio} setup={watch.ElapsedMilliseconds}ms");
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
