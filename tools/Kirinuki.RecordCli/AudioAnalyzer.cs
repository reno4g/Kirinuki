using NAudio.Wave;

namespace Kirinuki.RecordCli;

/// <summary>Checks that a recorded file really contains sound, without playing it.</summary>
internal static class AudioAnalyzer
{
    public static void Report(string path)
    {
        using var reader = new MediaFoundationReader(path);
        var sampleProvider = reader.ToSampleProvider();
        var buffer = new float[reader.WaveFormat.SampleRate * reader.WaveFormat.Channels / 10]; // 100 ms
        var peak = 0f;
        var loudWindows = new List<string>();
        var window = 0;

        int read;
        while ((read = sampleProvider.Read(buffer.AsSpan())) > 0)
        {
            var windowPeak = 0f;
            for (var i = 0; i < read; i++) windowPeak = Math.Max(windowPeak, Math.Abs(buffer[i]));
            peak = Math.Max(peak, windowPeak);
            if (windowPeak > 0.01f) loudWindows.Add($"{window / 10.0:0.0}s");
            window++;
        }
        Console.WriteLine($"audio format={reader.WaveFormat} length={reader.TotalTime.TotalSeconds:0.0}s peak={peak:0.000}");
        Console.WriteLine(loudWindows.Count == 0
            ? "audio is silent"
            : $"sound at: {string.Join(", ", loudWindows.Take(12))}{(loudWindows.Count > 12 ? " …" : "")}");
    }
}
