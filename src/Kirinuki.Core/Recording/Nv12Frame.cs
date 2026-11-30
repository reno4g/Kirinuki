namespace Kirinuki.Core.Recording;

/// <summary>A rectangle to hide, in the video's own pixels.</summary>
public readonly record struct FrameArea(int X, int Y, int Width, int Height)
{
    public bool IsEmpty => Width <= 0 || Height <= 0;

    /// <summary>
    /// Cuts the rectangle down to the frame and to even edges: chroma is stored at half
    /// resolution, so odd edges would leave a one pixel fringe of the original.
    /// </summary>
    public FrameArea Clamp(int frameWidth, int frameHeight)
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

        return new FrameArea(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
    }
}

/// <summary>
/// Works on decoded video frames. They come out of the decoder as NV12 â brightness in
/// one plane, colour at half resolution in another â and both hiding areas and cutting
/// the picture down are done there directly, so nothing else about the frame is converted
/// on the way through.
/// </summary>
public static class Nv12Frame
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
    public static void Mosaic(Span<byte> frame, int width, int height, int stride,
        IReadOnlyList<FrameArea> areas, int block)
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
            var chroma = new FrameArea(area.X / 2, area.Y / 2, area.Width / 2, area.Height / 2);
            Average(frame[chromaOffset..], stride, chroma, Math.Max(2, block / 2), samplesPerPixel: 2);
        }
    }

    /// <summary>
    /// Copies the part of the frame inside <paramref name="area"/> into a frame of its own.
    /// The area has to sit on even edges, which <see cref="FrameArea.Clamp"/> takes care of:
    /// a colour sample covers two pixels each way and cannot be cut in half.
    /// </summary>
    public static void Crop(ReadOnlySpan<byte> frame, int height, int stride, FrameArea area,
        Span<byte> destination, int destinationStride)
    {
        if (area.IsEmpty) throw new ArgumentException("åãæãç¯å²ãããã¾ããã", nameof(area));
        if (area.X % 2 != 0 || area.Y % 2 != 0 || area.Width % 2 != 0 || area.Height % 2 != 0)
        {
            throw new ArgumentException("åãæãç¯å²ã¯å¶æ°ãã¯ã»ã«ã§æå®ãã¦ãã ããã", nameof(area));
        }
        ArgumentOutOfRangeException.ThrowIfLessThan(destinationStride, area.Width);
        if (area.X + area.Width > stride || area.Y + area.Height > height)
        {
            throw new ArgumentException("åãæãç¯å²ããã¬ã¼ã ããã¯ã¿åºãã¦ãã¾ãã", nameof(area));
        }

        var chroma = stride * height;
        var destinationChroma = destinationStride * area.Height;
        for (var row = 0; row < area.Height; row++)
        {
            frame.Slice((area.Y + row) * stride + area.X, area.Width)
                .CopyTo(destination.Slice(row * destinationStride, area.Width));
        }
        // The colour plane has half the lines; each one holds pairs of bytes per sample,
        // so an even x in pixels is the same offset in bytes.
        for (var row = 0; row < area.Height / 2; row++)
        {
            frame.Slice(chroma + (area.Y / 2 + row) * stride + area.X, area.Width)
                .CopyTo(destination.Slice(destinationChroma + row * destinationStride, area.Width));
        }
    }

    /// <summary>Replaces every block in the area with its own average.</summary>
    private static void Average(Span<byte> plane, int stride, FrameArea area, int block, int samplesPerPixel)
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
