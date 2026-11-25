namespace Kirinuki.Core.Recording;

public enum VideoQuality { High, Standard, Scaled }

/// <summary>Encoder settings derived from the source size and the chosen quality.</summary>
public sealed record VideoFormat(int Width, int Height, int Fps, int BitrateBps)
{
    public double MegabytesPerMinute => Math.Round(BitrateBps / 8.0 * 60 / (1024 * 1024), 1);
}

public static class VideoFormatPlanner
{
    /// <summary>H.264 hardware encoders stop here; larger needs HEVC, which is out of scope.</summary>
    public const int MaxDimension = 4096;

    public const int MinBitrate = 1_500_000;
    public const int MaxBitrate = 60_000_000;

    private static double BitsPerPixel(VideoQuality quality) => quality switch
    {
        VideoQuality.High => 0.08,
        VideoQuality.Scaled => 0.05,
        _ => 0.04,
    };

    public static VideoFormat Plan(int sourceWidth, int sourceHeight, VideoQuality quality, int fps)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(sourceWidth, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(sourceHeight, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(fps, 1);

        var scale = quality == VideoQuality.Scaled ? 0.5 : 1.0;
        // Downscale anything the encoder cannot take, keeping the aspect ratio.
        scale = Math.Min(scale, Math.Min((double)MaxDimension / sourceWidth, (double)MaxDimension / sourceHeight));

        var width = EvenSize(sourceWidth * scale);
        var height = EvenSize(sourceHeight * scale);
        var bitrate = (int)Math.Clamp((long)(width * (double)height * fps * BitsPerPixel(quality)), MinBitrate, MaxBitrate);
        return new VideoFormat(width, height, fps, bitrate);
    }

    /// <summary>H.264 in NV12 needs even dimensions.</summary>
    private static int EvenSize(double value)
    {
        var size = (int)Math.Round(value);
        size -= size % 2;
        return Math.Clamp(size, 2, MaxDimension);
    }
}
