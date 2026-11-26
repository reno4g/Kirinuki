using System.Windows;
using System.Windows.Media;
using Kirinuki.Core.Editing;

namespace Kirinuki.Core.Tests;

public class EffectShapeTests
{
    private static Annotation Mosaic(EffectShape shape, double x1 = 10, double y1 = 10, double x2 = 50, double y2 = 50) =>
        new() { Kind = AnnotationKind.Mosaic, Shape = shape, X1 = x1, Y1 = y1, X2 = x2, Y2 = y2 };

    [Fact]
    public void AnEllipseCoversItsMiddleButNotTheCornersOfItsBox()
    {
        var a = Mosaic(EffectShape.Ellipse);

        Assert.True(EffectGeometry.Contains(a, new Point(30, 30), tolerance: 0));
        Assert.False(EffectGeometry.Contains(a, new Point(11, 11), tolerance: 0));
    }

    [Fact]
    public void ATracedShapeIsKeptRelativeToItsBoxAndComesBackUnchanged()
    {
        var a = Mosaic(EffectShape.Freehand);
        Point[] traced = [new(20, 20), new(60, 20), new(60, 60), new(20, 60)];

        EffectGeometry.SetTraced(a, traced);

        Assert.Equal(new Rect(20, 20, 40, 40), a.Span);
        Assert.Equal(traced, EffectGeometry.TracedPoints(a));
    }

    [Fact]
    public void ATracedShapeFollowsItsBoxWhenItIsMovedAndResized()
    {
        var a = Mosaic(EffectShape.Freehand);
        EffectGeometry.SetTraced(a, [new(0, 0), new(10, 0), new(10, 10)]);

        a.Offset(100, 100);
        Assert.Equal(new Point(100, 100), EffectGeometry.TracedPoints(a)[0]);

        // Twice as wide: the outline stretches with it.
        a.X2 = a.X1 + 20;
        Assert.Equal(new Point(120, 100), EffectGeometry.TracedPoints(a)[1]);
    }

    [Fact]
    public void TurningAShapeGrowsTheAreaItCovers()
    {
        var upright = Mosaic(EffectShape.Rectangle);
        var turned = Mosaic(EffectShape.Rectangle);
        turned.Angle = 45;

        Assert.Equal(new Rect(10, 10, 40, 40), EffectGeometry.Bounds(upright));
        var bounds = EffectGeometry.Bounds(turned);
        Assert.True(bounds.Width > 55 && bounds.Width < 58, $"width was {bounds.Width}");
        Assert.Equal(30, bounds.X + bounds.Width / 2, 3);
    }

    [Fact]
    public void ATurnedShapeIsPickedUpWhereItLooksLikeItIs()
    {
        var a = Mosaic(EffectShape.Rectangle, 20, 40, 80, 60);
        a.Angle = 90;

        // Turned upright, so the long side now runs down the middle.
        Assert.True(EffectGeometry.Contains(a, new Point(50, 70), tolerance: 0));
        Assert.False(EffectGeometry.Contains(a, new Point(75, 50), tolerance: 0));
    }

    [Fact]
    public void HandlesOfATurnedShapeSitOnItsTurnedCorners()
    {
        var a = Mosaic(EffectShape.Rectangle, 0, 0, 40, 20);
        a.Angle = 90;

        var topLeft = AnnotationGeometry.Position(a, new Handle(true, true));

        // The middle stays put and the corner swings a quarter turn around it.
        Assert.Equal(30, topLeft.X, 3);
        Assert.Equal(-10, topLeft.Y, 3);
    }

    [Fact]
    public void ResizingATurnedShapeLeavesTheOppositeCornerWhereItWas()
    {
        var a = Mosaic(EffectShape.Rectangle, 0, 0, 40, 20);
        a.Angle = 30;
        var opposite = new Handle(false, false);
        var before = AnnotationGeometry.Position(a, opposite);

        AnnotationGeometry.MoveHandle(a, new Handle(true, true), new Point(-10, -10));

        var after = AnnotationGeometry.Position(a, opposite);
        Assert.Equal(before.X, after.X, 3);
        Assert.Equal(before.Y, after.Y, 3);
    }

    [Fact]
    public void TheTurnHandleSitsAboveTheShapeAndFollowsTheAngle()
    {
        var a = Mosaic(EffectShape.Rectangle, 0, 0, 40, 40);

        Assert.Equal(new Point(20, -30), AnnotationGeometry.TurnHandle(a, 30)!.Value);
        // Dragging it to the right of the middle is a quarter turn.
        Assert.Equal(90, AnnotationGeometry.AngleTowards(a, new Point(100, 20)), 3);
        Assert.Equal(0, AnnotationGeometry.AngleTowards(a, new Point(20, -100)), 3);
    }

    [Fact]
    public void OnlyEffectsCanBeTurned() =>
        Assert.Null(AnnotationGeometry.TurnHandle(new Annotation { Kind = AnnotationKind.Rectangle, X2 = 10, Y2 = 10 }, 30));

    [Fact]
    public void ACopyDoesNotShareItsTracedOutline()
    {
        var a = Mosaic(EffectShape.Freehand);
        EffectGeometry.SetTraced(a, [new(0, 0), new(10, 0), new(10, 10)]);

        var copy = a.Clone();
        copy.Path[0] = 0.5;

        Assert.Equal(0, a.Path[0]);
    }

    [Fact]
    public void AnEllipseMosaicLeavesTheCornersOfItsBoxAlone() => TestImages.RunSta(() =>
    {
        var original = TestImages.Create(60, 60, (x, y) => (x + y) % 2 == 0 ? Colors.Black : Colors.White);
        var document = new EditDocument();
        document.Annotations.Add(Mosaic(EffectShape.Ellipse, 10, 10, 50, 50));

        var result = EditRenderer.Render(original, document);

        // The middle is flattened to one tone; the corner of the box keeps the pattern.
        Assert.Equal(TestImages.PixelAt(result, 29, 30), TestImages.PixelAt(result, 30, 30));
        Assert.NotEqual(TestImages.PixelAt(result, 11, 11), TestImages.PixelAt(result, 12, 11));
    });

    [Fact]
    public void ATracedMosaicOnlyCoversWhatWasTraced() => TestImages.RunSta(() =>
    {
        var original = TestImages.Create(60, 60, (x, y) => (x + y) % 2 == 0 ? Colors.Black : Colors.White);
        var document = new EditDocument();
        var a = Mosaic(EffectShape.Freehand);
        // A triangle in the top left of the image.
        EffectGeometry.SetTraced(a, [new(5, 5), new(45, 5), new(5, 45)]);
        document.Annotations.Add(a);

        var result = EditRenderer.Render(original, document);

        Assert.Equal(TestImages.PixelAt(result, 10, 10), TestImages.PixelAt(result, 11, 10));
        Assert.NotEqual(TestImages.PixelAt(result, 40, 40), TestImages.PixelAt(result, 41, 40));
    });
}
