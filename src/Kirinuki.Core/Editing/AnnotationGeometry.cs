using System.Windows;

namespace Kirinuki.Core.Editing;

/// <summary>A drag handle: which of the two defining coordinates it moves on each axis.</summary>
public readonly record struct Handle(bool UsesX1, bool UsesY1);

public static class AnnotationGeometry
{
    /// <summary>Area the annotation occupies, used for selection outlines and text hit testing.</summary>
    public static Rect Bounds(Annotation a)
    {
        if (a.Kind == AnnotationKind.Text)
        {
            var text = AnnotationPainter.CreateText(string.IsNullOrEmpty(a.Text) ? WithText(a, " ") : a);
            return new Rect(a.X1, a.Y1, Math.Max(text.WidthIncludingTrailingWhitespace, 1), text.Height);
        }
        if (a.IsEffect) return EffectGeometry.Bounds(a);
        var bounds = a.Span;
        bounds.Inflate(AnnotationStyle.StrokeWidth(a.StrokeLevel) / 2, AnnotationStyle.StrokeWidth(a.StrokeLevel) / 2);
        return bounds;
    }

    public static bool HitTest(Annotation a, Point p, double tolerance)
    {
        var reach = tolerance + AnnotationStyle.StrokeWidth(a.StrokeLevel) / 2;
        switch (a.Kind)
        {
            case AnnotationKind.Arrow:
            case AnnotationKind.Line:
                return DistanceToSegment(p, a.P1, a.P2) <= reach;
            case AnnotationKind.Rectangle:
                var outer = a.Span;
                outer.Inflate(reach, reach);
                var inner = a.Span;
                inner.Inflate(-reach, -reach);
                return outer.Contains(p) && (inner.IsEmpty || !inner.Contains(p));
            case AnnotationKind.Mosaic:
            case AnnotationKind.Blur:
                return EffectGeometry.Contains(a, p, tolerance);
            default:
                var area = Bounds(a);
                area.Inflate(tolerance, tolerance);
                return area.Contains(p);
        }
    }

    /// <summary>Topmost annotation under the point, or null.</summary>
    public static Annotation? HitTestTopmost(IReadOnlyList<Annotation> annotations, Point p, double tolerance)
    {
        for (var i = annotations.Count - 1; i >= 0; i--)
        {
            if (HitTest(annotations[i], p, tolerance)) return annotations[i];
        }
        return null;
    }

    public static IReadOnlyList<Handle> Handles(Annotation a) => a.Kind switch
    {
        AnnotationKind.Text => [],
        AnnotationKind.Arrow or AnnotationKind.Line => [new(true, true), new(false, false)],
        _ => [new(true, true), new(false, true), new(true, false), new(false, false)],
    };

    /// <summary>Where the handle sits on screen; a turned shape carries its corners round with it.</summary>
    public static Point Position(Annotation a, Handle h)
    {
        var corner = new Point(h.UsesX1 ? a.X1 : a.X2, h.UsesY1 ? a.Y1 : a.Y2);
        return a.IsTurned ? EffectGeometry.Turn(corner, Middle(a), a.Angle) : corner;
    }

    public static void MoveHandle(Annotation a, Handle h, Point to)
    {
        if (!a.IsTurned)
        {
            if (h.UsesX1) a.X1 = to.X; else a.X2 = to.X;
            if (h.UsesY1) a.Y1 = to.Y; else a.Y2 = to.Y;
            return;
        }

        // On a turned shape the drag is in screen space: undo the turn to find the corner,
        // then shift the whole shape so the opposite corner stays where it looked.
        var opposite = new Handle(!h.UsesX1, !h.UsesY1);
        var anchor = Position(a, opposite);
        var local = EffectGeometry.Turn(to, Middle(a), -a.Angle);
        if (h.UsesX1) a.X1 = local.X; else a.X2 = local.X;
        if (h.UsesY1) a.Y1 = local.Y; else a.Y2 = local.Y;
        var moved = Position(a, opposite);
        a.Offset(anchor.X - moved.X, anchor.Y - moved.Y);
    }

    public static Point Middle(Annotation a)
    {
        var span = a.Span;
        return new Point(span.X + span.Width / 2, span.Y + span.Height / 2);
    }

    /// <summary>
    /// Where the turn handle sits, above the top edge of the shape, or null for the kinds
    /// that cannot be turned.
    /// </summary>
    public static Point? TurnHandle(Annotation a, double distance)
    {
        if (!a.IsEffect) return null;
        var span = a.Span;
        if (span.Width <= 0 || span.Height <= 0) return null;
        var above = new Point(span.X + span.Width / 2, span.Y - distance);
        return a.IsTurned ? EffectGeometry.Turn(above, Middle(a), a.Angle) : above;
    }

    /// <summary>The angle that puts the turn handle under the given point.</summary>
    public static double AngleTowards(Annotation a, Point point)
    {
        var middle = Middle(a);
        var degrees = Math.Atan2(point.Y - middle.Y, point.X - middle.X) * 180 / Math.PI + 90;
        return (degrees % 360 + 360) % 360;
    }

    public static double DistanceToSegment(Point p, Point a, Point b)
    {
        var ab = b - a;
        var lengthSquared = ab.LengthSquared;
        if (lengthSquared == 0) return (p - a).Length;
        var t = Math.Clamp(Vector.Multiply(p - a, ab) / lengthSquared, 0, 1);
        return (p - (a + ab * t)).Length;
    }

    private static Annotation WithText(Annotation a, string text)
    {
        var copy = a.Clone();
        copy.Text = text;
        return copy;
    }
}
