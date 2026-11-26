using Kirinuki.Core.Recording;

namespace Kirinuki.Core.Tests;

public class Nv12MosaicTests
{
    private const int Width = 16;
    private const int Height = 8;
    private const int Stride = 20; // Padded, as a decoder would hand it over.

    /// <summary>Brightness rises with x, colour with y, so averaging is easy to check.</summary>
    private static byte[] Frame()
    {
        var frame = new byte[Stride * Height + Stride * (Height / 2)];
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++) frame[y * Stride + x] = (byte)(x * 4);
        }
        for (var y = 0; y < Height / 2; y++)
        {
            for (var x = 0; x < Width; x++) frame[Stride * Height + y * Stride + x] = (byte)(100 + y);
        }
        return frame;
    }

    [Fact]
    public void BlocksInsideTheAreaBecomeFlat()
    {
        var frame = Frame();

        Nv12Mosaic.Apply(frame, Width, Height, Stride, [new MosaicArea(0, 0, 4, 4)], block: 4);

        // The block covered x 0..3, whose values are 0, 4, 8 and 12.
        for (var y = 0; y < 4; y++)
        {
            for (var x = 0; x < 4; x++) Assert.Equal(6, frame[y * Stride + x]);
        }
    }

    [Fact]
    public void PixelsOutsideTheAreaAreLeftAlone()
    {
        var frame = Frame();
        var before = (byte[])frame.Clone();

        Nv12Mosaic.Apply(frame, Width, Height, Stride, [new MosaicArea(0, 0, 4, 4)], block: 4);

        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                if (x < 4 && y < 4) continue;
                Assert.Equal(before[y * Stride + x], frame[y * Stride + x]);
            }
        }
        // Padding between the lines is never written either.
        for (var y = 0; y < Height; y++)
        {
            for (var x = Width; x < Stride; x++) Assert.Equal(before[y * Stride + x], frame[y * Stride + x]);
        }
    }

    [Fact]
    public void ColourIsAveragedAtHalfResolution()
    {
        var frame = Frame();
        var chroma = Stride * Height;

        // Half the height, so only the first two of the four colour lines are covered.
        Nv12Mosaic.Apply(frame, Width, Height, Stride, [new MosaicArea(0, 0, 8, 4)], block: 8);

        Assert.Equal(100, frame[chroma + 0]);          // average of 100 and 101
        Assert.Equal(100, frame[chroma + Stride]);
        Assert.Equal(102, frame[chroma + 2 * Stride]); // untouched
        Assert.Equal(103, frame[chroma + 3 * Stride]);
    }

    [Fact]
    public void AreasAreClampedToTheFrameAndToEvenEdges()
    {
        var area = new MosaicArea(-5, 3, 100, 100).Clamp(Width, Height);

        Assert.Equal(new MosaicArea(0, 2, Width, Height - 2), area);
    }

    [Fact]
    public void ARectangleDraggedBackwardsStillCoversTheSameArea() =>
        Assert.Equal(new MosaicArea(2, 2, 6, 4), new MosaicArea(8, 6, -6, -4).Clamp(Width, Height));

    [Fact]
    public void EmptyAreasAreIgnored()
    {
        var frame = Frame();
        var before = (byte[])frame.Clone();

        Nv12Mosaic.Apply(frame, Width, Height, Stride, [new MosaicArea(4, 4, 0, 0), new MosaicArea(2, 2, 1, 0)], block: 4);

        Assert.Equal(before, frame);
    }

    [Fact]
    public void TheBlockSizeGrowsWithTheFrameAndStaysEven()
    {
        Assert.Equal(12, Nv12Mosaic.BlockFor(640));
        Assert.Equal(20, Nv12Mosaic.BlockFor(1920));
        Assert.Equal(0, Nv12Mosaic.BlockFor(3440) % 2);
    }

    [Fact]
    public void AFrameTooSmallForItsSizeIsRejected() =>
        Assert.Throws<ArgumentException>(() =>
            Nv12Mosaic.Apply(new byte[10], Width, Height, Stride, [new MosaicArea(0, 0, 4, 4)], block: 4));
}
