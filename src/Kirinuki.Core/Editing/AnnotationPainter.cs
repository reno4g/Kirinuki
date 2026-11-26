using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Kirinuki.Core.Editing;

/// <summary>
/// Draws the original image plus annotations. Shared by the editor's live view and the
/// final export so what you see is exactly what gets saved.
/// </summary>
public static class AnnotationPainter
{
    private static readonly Typeface TextTypeface = new(new FontFamily("Yu Gothic UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
    private static readonly Brush OutlineBrush = Frozen(new SolidColorBrush(Colors.White));

    public static void Paint(DrawingContext dc, BitmapSource original, IEnumerable<Annotation> annotations)
    {
        dc.DrawImage(original, new Rect(0, 0, original.PixelWidth, original.PixelHeight));
        foreach (var annotation in annotations)
        {
            PaintAnnotation(dc, original, annotation);
        }
    }

    public static void PaintAnnotation(DrawingContext dc, BitmapSource original, Annotation a)
    {
        switch (a.Kind)
        {
            case AnnotationKind.Mosaic:
            case AnnotationKind.Blur:
                PaintEffect(dc, original, a);
                break;
            case AnnotationKind.Rectangle:
                dc.DrawRectangle(null, StrokePen(a), a.Span);
                break;
            case AnnotationKind.Line:
                dc.DrawLine(StrokePen(a), a.P1, a.P2);
                break;
            case AnnotationKind.Arrow:
                PaintArrow(dc, a);
                break;
            case AnnotationKind.Text:
                PaintText(dc, a);
                break;
        }
    }

    /// <summary>
    /// Pixelates (or blurs) the box the shape sits in, then lets only the shape through.
    /// A plain upright box is drawn straight out, which is both the common case and the
    /// one where a brush would needlessly resample the pixels.
    /// </summary>
    private static void PaintEffect(DrawingContext dc, BitmapSource original, Annotation a)
    {
        var bounds = EffectGeometry.Bounds(a);
        var region = PixelRect.FromRect(bounds, original.PixelWidth, original.PixelHeight);
        if (region.IsEmpty) return;
        var effect = PixelEffects.Apply(original, a.Kind, region);
        var place = new Rect(region.X, region.Y, region.Width, region.Height);

        if (a.Shape == EffectShape.Rectangle && !a.IsTurned)
        {
            dc.DrawImage(effect, place);
            return;
        }

        var brush = new ImageBrush(effect)
        {
            Stretch = Stretch.Fill,
            TileMode = TileMode.None,
            Viewport = place,
            ViewportUnits = BrushMappingMode.Absolute,
        };
        brush.Freeze();
        // Filling the shape rather than clipping keeps its edge smooth.
        dc.DrawGeometry(brush, null, EffectGeometry.Build(a));
    }

    public static Brush BrushFor(string color)
    {
        try
        {
            return Frozen(new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)));
        }
        catch (FormatException)
        {
            return Frozen(new SolidColorBrush(Colors.Red));
        }
    }

    private static Pen StrokePen(Annotation a) =>
        Frozen(new Pen(BrushFor(a.Color), AnnotationStyle.StrokeWidth(a.StrokeLevel))
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round,
        });

    private static void PaintArrow(DrawingContext dc, Annotation a)
    {
        var width = AnnotationStyle.StrokeWidth(a.StrokeLevel);
        var vector = a.P2 - a.P1;
        var length = vector.Length;
        if (length < 0.5) return;
        var headLength = Math.Min(Math.Max(width * 4, 14), length);
        var headHalfWidth = headLength * 0.6;
        var direction = vector / length;
        var normal = new Vector(-direction.Y, direction.X);
        var headBase = a.P2 - direction * headLength;

        // Stop the shaft inside the head so its round cap doesn't poke out of the tip.
        dc.DrawLine(StrokePen(a), a.P1, a.P2 - direction * (headLength * 0.5));

        var head = new StreamGeometry();
        using (var ctx = head.Open())
        {
            ctx.BeginFigure(a.P2, isFilled: true, isClosed: true);
            ctx.LineTo(headBase + normal * headHalfWidth, isStroked: true, isSmoothJoin: true);
            ctx.LineTo(headBase - normal * headHalfWidth, isStroked: true, isSmoothJoin: true);
        }
        head.Freeze();
        var brush = BrushFor(a.Color);
        dc.DrawGeometry(brush, Frozen(new Pen(brush, 2) { LineJoin = PenLineJoin.Round }), head);
    }

    private static void PaintText(DrawingContext dc, Annotation a)
    {
        if (string.IsNullOrEmpty(a.Text)) return;
        var size = AnnotationStyle.TextSize(a.TextSizeLevel);
        var geometry = CreateText(a).BuildGeometry(a.P1);
        var outline = Frozen(new Pen(OutlineBrush, Math.Max(3, size * 0.2)) { LineJoin = PenLineJoin.Round });
        dc.DrawGeometry(null, outline, geometry);
        dc.DrawGeometry(BrushFor(a.Color), null, geometry);
    }

    public static FormattedText CreateText(Annotation a) =>
        new(a.Text, CultureInfo.GetCultureInfo("ja-JP"), FlowDirection.LeftToRight, TextTypeface,
            AnnotationStyle.TextSize(a.TextSizeLevel), BrushFor(a.Color), pixelsPerDip: 1.0);

    private static T Frozen<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
