using System.Diagnostics;
using System.IO;
using Kirinuki.Core.Recording;
using Kirinuki.Recording;

namespace Kirinuki.RecordCli;

/// <summary>
/// Developer harness for the always-on buffer: runs it for a while, saves the last stretch
/// and reports what landed on disk. Optionally records manually at the same time, which
/// should share the one capture.
/// </summary>
internal static class Replay
{
    /// <summary>replay &lt;folder&gt; &lt;retentionSec&gt; &lt;runSec&gt; &lt;saveSec&gt; [manual]</summary>
    public static void Run(IntPtr monitor, string[] args)
    {
        var folder = Path.GetFullPath(args[1]);
        var retention = TimeSpan.FromSeconds(double.Parse(args[2]));
        var run = TimeSpan.FromSeconds(double.Parse(args[3]));
        var window = TimeSpan.FromSeconds(double.Parse(args[4]));
        var manual = args.Length > 5 && args[5] == "manual";

        Console.WriteLine($"folder={folder} retention={retention.TotalSeconds}s run={run.TotalSeconds}s " +
                          $"save={window.TotalSeconds}s manual={manual} free={ReplayRecorder.FreeBytes(folder) / 1024.0 / 1024 / 1024:0.0}GB");

        var watch = Stopwatch.StartNew();
        using var replay = new ReplayRecorder(monitor,
            new ReplayOptions(new RecordingOptions(VideoQuality.Standard, 30, CaptureAudio: true), folder, retention));
        replay.Failed += message => Console.WriteLine($"FAILED {message}");
        replay.Start();
        Console.WriteLine($"started format={replay.Session.Format.Width}x{replay.Session.Format.Height} " +
                          $"audio={replay.Session.HasAudio} setup={watch.ElapsedMilliseconds}ms");

        MonitorRecorder? recorder = null;
        while (watch.Elapsed < run)
        {
            Thread.Sleep(TimeSpan.FromSeconds(5));
            var files = Directory.GetFiles(folder, "seg-*.mp4").Length;
            Console.WriteLine($"  t={watch.Elapsed.TotalSeconds:0}s buffered={replay.Buffered.TotalSeconds:0.0}s " +
                              $"files={files} disk={replay.Bytes / 1024.0 / 1024:0.0}MB");

            if (manual && recorder is null && watch.Elapsed > TimeSpan.FromSeconds(8))
            {
                // A manual recording joins the capture that is already running.
                recorder = new MonitorRecorder(replay.Session, Path.Combine(folder, "manual.mp4"));
                recorder.Start();
                Console.WriteLine("  manual recording attached");
            }
        }

        if (recorder is not null)
        {
            recorder.Stop();
            Console.WriteLine($"  manual frames={recorder.FramesWritten} duration={recorder.Duration.TotalSeconds:0.0}s " +
                              $"error={recorder.Error?.Message ?? "none"}");
            Report(Path.Combine(folder, "manual.mp4"));
        }

        // Keep a copy of the raw segments so a save can be compared with its sources.
        var kept = Path.Combine(folder, "kept");
        Directory.CreateDirectory(kept);
        foreach (var segment in Directory.GetFiles(folder, "seg-*.mp4"))
        {
            File.Copy(segment, Path.Combine(kept, Path.GetFileName(segment)), overwrite: true);
        }

        var destination = Path.Combine(folder, "replay-save.mp4");
        if (File.Exists(destination)) File.Delete(destination);
        var save = Stopwatch.StartNew();
        var log = new List<string>();
        var result = replay.Save(window, destination, keepAudio: true, log);
        Console.WriteLine($"saved in {save.ElapsedMilliseconds}ms duration={result.Duration.TotalSeconds:0.0}s");
        foreach (var line in log) Console.WriteLine($"  {line}");
        Report(destination);

        Console.WriteLine($"after save: files={Directory.GetFiles(folder, "seg-*.mp4").Length} " +
                          $"buffered={replay.Buffered.TotalSeconds:0.0}s");
    }

    private static void Report(string path)
    {
        if (Mp4Probe.TryRead(path) is { } probe)
        {
            Console.WriteLine($"  probe {Path.GetFileName(path)} {probe.Width}x{probe.Height} " +
                              $"{probe.Duration.TotalSeconds:0.0}s audio={probe.HasAudio} " +
                              $"size={new FileInfo(path).Length / 1024.0 / 1024:0.00}MB");
        }
        else
        {
            Console.WriteLine($"  probe {Path.GetFileName(path)} FAILED");
        }
    }
}
