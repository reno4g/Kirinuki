using Kirinuki.Core.Recording;

namespace Kirinuki.Core.Tests;

public class Nv12FrameTests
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

        Nv12Frame.Mosaic(frame, Width, Height, Stride, [new FrameArea(0, 0, 4, 4)], block: 4);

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

        Nv12Frame.Mosaic(frame, Width, Height, Stride, [new FrameArea(0, 0, 4, 4)], block: 4);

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
        Nv12Frame.Mosaic(frame, Width, Height, Stride, [new FrameArea(0, 0, 8, 4)], block: 8);

        Assert.Equal(100, frame[chroma + 0]);          // average of 100 and 101
        Assert.Equal(100, frame[chroma + Stride]);
        Assert.Equal(102, frame[chroma + 2 * Stride]); // untouched
        Assert.Equal(103, frame[chroma + 3 * Stride]);
    }

    [Fact]
    public void AreasAreClampedToTheFrameAndToEvenEdges()
    {
        var area = new FrameArea(-5, 3, 100, 100).Clamp(Width, Height);

        Assert.Equal(new FrameArea(0, 2, Width, Height - 2), area);
    }

    [Fact]
    public void ARectangleDraggedBackwardsStillCoversTheSameArea() =>
        Assert.Equal(new FrameArea(2, 2, 6, 4), new FrameArea(8, 6, -6, -4).Clamp(Width, Height));

    [Fact]
    public void EmptyAreasAreIgnored()
    {
        var frame = Frame();
        var before = (byte[])frame.Clone();

        Nv12Frame.Mosaic(frame, Width, Height, Stride, [new FrameArea(4, 4, 0, 0), new FrameArea(2, 2, 1, 0)], block: 4);

        Assert.Equal(before, frame);
    }

    [Fact]
    public void CroppingCopiesOnlyTheChosenPartOfThePicture()
    {
        var frame = Frame();
        const int cropStride = 8;
        var cropped = new byte[cropStride * 4 + cropStride * 2];

        Nv12Frame.Crop(frame, Height, Stride, new FrameArea(4, 2, 6, 4), cropped, cropStride);

        // Brightness rises with x, so the first column of the crop holds x = 4.
        Assert.Equal(16, cropped[0]);
        Assert.Equal(36, cropped[5]);
        Assert.Equal(16, cropped[cropStride]);
    }

    [Fact]
    public void CroppingTakesTheMatchingColourLines()
    {
        var frame = Frame();
        const int cropStride = 8;
        var cropped = new byte[cropStride * 4 + cropStride * 2];

        Nv12Frame.Crop(frame, Height, Stride, new FrameArea(4, 4, 6, 4), cropped, cropStride);

        // The colour plane has half the lines, so y = 4 in pixels is line 2 there.
        Assert.Equal(102, cropped[cropStride * 4]);
        Assert.Equal(103, cropped[cropStride * 5]);
    }

    [Fact]
    public void CroppingLeavesThePaddingOfTheNewFrameAlone()
    {
        var frame = Frame();
        const int cropStride = 8;
        var cropped = new byte[cropStride * 4 + cropStride * 2];
        Array.Fill(cropped, (byte)7);

        Nv12Frame.Crop(frame, Height, Stride, new FrameArea(0, 0, 6, 4), cropped, cropStride);

        Assert.Equal(7, cropped[6]);
        Assert.Equal(7, cropped[7]);
    }

    [Fact]
    public void AnAreaOnOddEdgesIsRejected()
    {
        var frame = Frame();
        var cropped = new byte[Stride * Height];

        Assert.Throws<ArgumentException>(() =>
            Nv12Frame.Crop(frame, Height, Stride, new FrameArea(3, 2, 6, 4), cropped, 8));
    }

    [Fact]
    public void AnAreaOutsideTheFrameIsRejected()
    {
        var frame = Frame();
        var cropped = new byte[Stride * Height];

        Assert.Throws<ArgumentException>(() =>
            Nv12Frame.Crop(frame, Height, Stride, new FrameArea(4, 6, 6, 8), cropped, 8));
    }

    [Fact]
    public void TheBlockSizeGrowsWithTheFrameAndStaysEven()
    {
        Assert.Equal(12, Nv12Frame.BlockFor(640));
        Assert.Equal(20, Nv12Frame.BlockFor(1920));
        Assert.Equal(0, Nv12Frame.BlockFor(3440) % 2);
    }

    [Fact]
    public void AFrameTooSmallForItsSizeIsRejected() =>
        Assert.Throws<ArgumentException>(() =>
            Nv12Frame.Mosaic(new byte[10], Width, Height, Stride, [new FrameArea(0, 0, 4, 4)], block: 4));
}
