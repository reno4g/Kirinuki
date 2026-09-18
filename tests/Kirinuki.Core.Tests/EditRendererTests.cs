using System.Windows.Media;
using Kirinuki.Core.Editing;

namespace Kirinuki.Core.Tests;

public class EditRendererTests
{
    private static readonly Color Red = Color.FromRgb(255, 0, 0);
    private static readonly Color Blue = Color.FromRgb(0, 0, 255);

    [Fact]
    public void Without_edits_output_matches_original() => TestImages.RunSta(() =>
    {
        var original = TestImages.Create(20, 10, (x, _) => x < 10 ? Red : Blue);

        var result = EditRenderer.Render(original, new EditDocument());

        Assert.Equal((20, 10), (result.PixelWidth, result.PixelHeight));
        Assert.Equal(Red, TestImages.PixelAt(result, 2, 5));
        Assert.Equal(Blue, TestImages.PixelAt(result, 17, 5));
    });

    [Fact]
    public void Crop_sets_size_and_offsets_content() => TestImages.RunSta(() =>
    {
        var original = TestImages.Create(20, 10, (x, _) => x < 10 ? Red : Blue);

        var result = EditRenderer.Render(original, new EditDocument { Crop = new PixelRect(10, 2, 6, 4) });

        Assert.Equal((6, 4), (result.PixelWidth, result.PixelHeight));
        Assert.Equal(Blue, TestImages.PixelAt(result, 0, 0));
        Assert.Equal(Blue, TestImages.PixelAt(result, 5, 3));
    });

    [Fact]
    public void Rectangle_is_drawn_in_its_color_on_the_border_only() => TestImages.RunSta(() =>
    {
        var original = TestImages.Solid(60, 60, Colors.White);
        var document = new EditDocument();
        document.Annotations.Add(new Annotation { Kind = AnnotationKind.Rectangle, X1 = 10, Y1 = 10, X2 = 50, Y2 = 50, Color = "#0000FF", StrokeLevel = 2 });

        var result = EditRenderer.Render(original, document);

        Assert.Equal(Blue, TestImages.PixelAt(result, 10, 30));
        Assert.Equal(Colors.White, TestImages.PixelAt(result, 30, 30));
    });

    [Fact]
    public void Annotations_are_positioned_relative_to_crop() => TestImages.RunSta(() =>
    {
        var original = TestImages.Solid(100, 100, Colors.White);
        var document = new EditDocument { Crop = new PixelRect(50, 50, 50, 50) };
        document.Annotations.Add(new Annotation { Kind = AnnotationKind.Line, X1 = 60, Y1 = 75, X2 = 90, Y2 = 75, Color = "#FF0000", StrokeLevel = 2 });

        var result = EditRenderer.Render(original, document);

        Assert.Equal(Red, TestImages.PixelAt(result, 25, 25));
    });

    [Fact]
    public void Mosaic_makes_each_block_uniform() => TestImages.RunSta(() =>
    {
        var original = TestImages.Create(48, 48, (x, y) => Color.FromRgb((byte)(x * 5), (byte)(y * 5), 0));
        var document = new EditDocument();
        document.Annotations.Add(new Annotation { Kind = AnnotationKind.Mosaic, X1 = 0, Y1 = 0, X2 = 24, Y2 = 24 });

        var result = EditRenderer.Render(original, document);

        var block = PixelEffects.MosaicBlock;
        Assert.Equal(TestImages.PixelAt(result, 0, 0), TestImages.PixelAt(result, block - 1, block - 1));
        Assert.NotEqual(TestImages.PixelAt(result, 0, 0), TestImages.PixelAt(result, block, 0));
        Assert.Equal(TestImages.PixelAt(original, 40, 40), TestImages.PixelAt(result, 40, 40));
    });

    [Fact]
    public void Blur_softens_a_hard_edge_inside_its_region() => TestImages.RunSta(() =>
    {
        var original = TestImages.Create(60, 20, (x, _) => x < 30 ? Colors.Black : Colors.White);
        var document = new EditDocument();
        document.Annotations.Add(new Annotation { Kind = AnnotationKind.Blur, X1 = 0, Y1 = 0, X2 = 60, Y2 = 20 });

        var result = EditRenderer.Render(original, document);

        var nearEdge = TestImages.PixelAt(result, 29, 10);
        Assert.InRange(nearEdge.R, 40, 215);
    });

    [Fact]
    public void Text_is_drawn_near_its_anchor() => TestImages.RunSta(() =>
    {
        var original = TestImages.Solid(200, 80, Colors.White);
        var document = new EditDocument();
        document.Annotations.Add(new Annotation { Kind = AnnotationKind.Text, X1 = 10, Y1 = 10, Text = "■■■", Color = "#FF0000", TextSizeLevel = 2 });

        var result = EditRenderer.Render(original, document);

        var bounds = AnnotationGeometry.Bounds(document.Annotations[0]);
        var redPixels = 0;
        for (var x = (int)bounds.Left; x < (int)bounds.Right; x += 2)
        {
            for (var y = (int)bounds.Top; y < (int)bounds.Bottom; y += 2)
            {
                if (TestImages.PixelAt(result, x, y) == Red) redPixels++;
            }
        }
        Assert.True(redPixels > 20, $"expected red text pixels, got {redPixels}");
    });
}
