namespace Kirinuki.Core.Recording;

/// <summary>A rectangle to hide, in the video's own pixels.</summary>
public readonly record struct MosaicArea(int X, int Y, int Width, int Height)
{
    public bool IsEmpty => Width <= 0 || Height <= 0;

    /// <summary>
    /// Cuts the rectangle down to the frame and to even edges: chroma is stored at half
    /// resolution, so odd edges would leave a one pixel fringe of the original.
    /// </summary>
    public MosaicArea Clamp(int frameWidth, int frameHeight)
    {
        var left = Math.Clamp(Math.Min(X, X + Width), 0, frameWidth);
        var top = Math.Clamp(Math.Min(Y, Y + Height), 0, frameHeight);
        var right = Math.Clamp(Math.Max(X, X + Width), 0, frameWidth);
        var bottom = Math.Clamp(Math.Max(Y, Y + Height), 0, frameHeight);

        left -= left % 2;
        top -= top % 2;
        right += right % 2;
        bottom += bottom % 2;
        right = Math.Min(right, frameWidth - frameWidth % 2);
        bottom = Math.Min(bottom, frameHeight - frameHeight % 2);

        return new MosaicArea(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
    }
}

/// <summary>
/// Blocks out areas of a decoded video frame. Frames come out of the decoder as NV12
/// (brightness in one plane, colour at half resolution in another), and the mosaic is
/// applied there directly: only the hidden areas are touched, and nothing else about the
/// frame is converted on the way through.
/// </summary>
public static class Nv12Mosaic
{
    /// <summary>Coarse enough to hide text at any size the recorder produces.</summary>
    public static int BlockFor(int frameWidth)
    {
        var block = Math.Max(12, frameWidth / 100);
        return block + block % 2;
    }

    /// <summary>
    /// Averages each block inside every area. <paramref name="frame"/> holds the brightness
    /// plane first (<paramref name="stride"/> bytes per line) and the colour plane right
    /// after it, at half the height with pairs of bytes per colour sample.
    /// </summary>
    public static void Apply(Span<byte> frame, int width, int height, int stride,
        IReadOnlyList<MosaicArea> areas, int block)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(stride, width);
        ArgumentOutOfRangeException.ThrowIfLessThan(block, 2);
        var chromaOffset = stride * height;
        if (frame.Length < chromaOffset + stride * (height / 2)) throw new ArgumentException("フレームの大きさが合いません。", nameof(frame));

        foreach (var raw in areas)
        {
            var area = raw.Clamp(width, height);
            if (area.IsEmpty) continue;

            Average(frame[..chromaOffset], stride, area, block, samplesPerPixel: 1);
            // The colour plane covers two pixels in each direction, with U and V interleaved.
            var chroma = new MosaicArea(area.X / 2, area.Y / 2, area.Width / 2, area.Height / 2);
            Average(frame[chromaOffset..], stride, chroma, Math.Max(2, block / 2), samplesPerPixel: 2);
        }
    }

    /// <summary>Replaces every block in the area with its own average.</summary>
    private static void Average(Span<byte> plane, int stride, MosaicArea area, int block, int samplesPerPixel)
    {
        for (var top = area.Y; top < area.Y + area.Height; top += block)
        {
            var bottom = Math.Min(top + block, area.Y + area.Height);
            for (var left = area.X; left < area.X + area.Width; left += block)
            {
                var right = Math.Min(left + block, area.X + area.Width);
                for (var sample = 0; sample < samplesPerPixel; sample++)
                {
                    var total = 0;
                    var count = 0;
                    for (var y = top; y < bottom; y++)
                    {
                        var row = y * stride;
                        for (var x = left; x < right; x++)
                        {
                            total += plane[row + x * samplesPerPixel + sample];
                            count++;
                        }
                    }
                    if (count == 0) continue;
                    var value = (byte)(total / count);
                    for (var y = top; y < bottom; y++)
                    {
                        var row = y * stride;
                        for (var x = left; x < right; x++) plane[row + x * samplesPerPixel + sample] = value;
                    }
                }
            }
        }
    }
}
