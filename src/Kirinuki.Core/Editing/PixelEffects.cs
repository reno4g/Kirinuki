using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Kirinuki.Core.Editing;

/// <summary>
/// CPU mosaic/blur on a region of the original image. Results are full-resolution
/// bitmaps of the region, so drawing them needs no special scaling mode.
/// </summary>
public static class PixelEffects
{
    public const int MosaicBlock = 12;
    public const int BlurRadius = 10;

    private const int CacheLimit = 64;
    private static readonly Dictionary<(BitmapSource, AnnotationKind, PixelRect), BitmapSource> Cache = new();
    private static readonly object CacheLock = new();

    /// <summary>Cached: the editor repaints every mouse move and the source never changes during a session.</summary>
    public static BitmapSource Apply(BitmapSource original, AnnotationKind kind, PixelRect region)
    {
        var key = (original, kind, region);
        lock (CacheLock)
        {
            if (Cache.TryGetValue(key, out var cached)) return cached;
        }
        var result = kind == AnnotationKind.Mosaic ? Mosaic(original, region) : Blur(original, region);
        lock (CacheLock)
        {
            if (Cache.Count >= CacheLimit) Cache.Clear();
            Cache[key] = result;
        }
        return result;
    }

    public static BitmapSource Mosaic(BitmapSource original, PixelRect region, int block = MosaicBlock)
    {
        var (pixels, w, h) = ReadRegion(original, region);
        for (var by = 0; by < h; by += block)
        {
            for (var bx = 0; bx < w; bx += block)
            {
                var bw = Math.Min(block, w - bx);
                var bh = Math.Min(block, h - by);
                long b = 0, g = 0, r = 0, a = 0;
                for (var y = by; y < by + bh; y++)
                {
                    for (var x = bx; x < bx + bw; x++)
                    {
                        var i = (y * w + x) * 4;
                        b += pixels[i]; g += pixels[i + 1]; r += pixels[i + 2]; a += pixels[i + 3];
                    }
                }
                var n = bw * bh;
                for (var y = by; y < by + bh; y++)
                {
                    for (var x = bx; x < bx + bw; x++)
                    {
                        var i = (y * w + x) * 4;
                        pixels[i] = (byte)(b / n); pixels[i + 1] = (byte)(g / n);
                        pixels[i + 2] = (byte)(r / n); pixels[i + 3] = (byte)(a / n);
                    }
                }
            }
        }
        return ToBitmap(pixels, w, h);
    }

    /// <summary>Three box-blur passes per axis approximate a Gaussian.</summary>
    public static BitmapSource Blur(BitmapSource original, PixelRect region, int radius = BlurRadius)
    {
        var (pixels, w, h) = ReadRegion(original, region);
        var buffer = new byte[pixels.Length];
        for (var pass = 0; pass < 3; pass++)
        {
            BoxBlur(pixels, buffer, w, h, radius, horizontal: true);
            BoxBlur(buffer, pixels, w, h, radius, horizontal: false);
        }
        return ToBitmap(pixels, w, h);
    }

    private static void BoxBlur(byte[] src, byte[] dst, int w, int h, int radius, bool horizontal)
    {
        var lines = horizontal ? h : w;
        var length = horizontal ? w : h;
        var window = radius * 2 + 1;
        Span<int> sum = stackalloc int[4];
        for (var line = 0; line < lines; line++)
        {
            int Index(int pos)
            {
                pos = Math.Clamp(pos, 0, length - 1);
                return (horizontal ? line * w + pos : pos * w + line) * 4;
            }

            sum.Clear();
            for (var k = -radius; k <= radius; k++)
            {
                var i = Index(k);
                for (var c = 0; c < 4; c++) sum[c] += src[i + c];
            }
            for (var pos = 0; pos < length; pos++)
            {
                var o = Index(pos);
                for (var c = 0; c < 4; c++) dst[o + c] = (byte)(sum[c] / window);
                var add = Index(pos + radius + 1);
                var remove = Index(pos - radius);
                for (var c = 0; c < 4; c++) sum[c] += src[add + c] - src[remove + c];
            }
        }
    }

    private static (byte[] Pixels, int Width, int Height) ReadRegion(BitmapSource original, PixelRect region)
    {
        BitmapSource source = original.Format == PixelFormats.Pbgra32 || original.Format == PixelFormats.Bgra32
            ? original
            : new FormatConvertedBitmap(original, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[region.Width * region.Height * 4];
        source.CopyPixels(region.ToInt32Rect(), pixels, region.Width * 4, 0);
        return (pixels, region.Width, region.Height);
    }

    private static BitmapSource ToBitmap(byte[] pixels, int w, int h)
    {
        var bitmap = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, pixels, w * 4);
        bitmap.Freeze();
        return bitmap;
    }
}
