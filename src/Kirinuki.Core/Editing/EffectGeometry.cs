using System.Windows;
using System.Windows.Media;

namespace Kirinuki.Core.Editing;

/// <summary>
/// The outline a mosaic or blur is cut to: a box, an ellipse, or a traced shape, any of
/// them turned at an angle. Everything is in original-image pixels, and the same geometry
/// is used for drawing, for the selection outline and for picking one up with the mouse,
/// so they can never drift apart.
/// </summary>
public static class EffectGeometry
{
    public static Geometry Build(Annotation a)
    {
        var span = a.Span;
        Geometry geometry = a.Shape switch
        {
            EffectShape.Ellipse => new EllipseGeometry(span),
            EffectShape.Freehand => TracedGeometry(a, span),
            _ => new RectangleGeometry(span),
        };
        if (a.IsTurned)
        {
            geometry.Transform = new RotateTransform(a.Angle, span.X + span.Width / 2, span.Y + span.Height / 2);
        }
        geometry.Freeze();
        return geometry;
    }

    /// <summary>The area the shape covers once turned, which is what has to be pixelated.</summary>
    public static Rect Bounds(Annotation a) => a.Shape == EffectShape.Rectangle && !a.IsTurned ? a.Span : Build(a).Bounds;

    public static bool Contains(Annotation a, Point point, double tolerance)
    {
        var geometry = Build(a);
        if (geometry.FillContains(point)) return true;
        // A shape thinner than the tolerance would otherwise be impossible to grab.
        var reach = Bounds(a);
        reach.Inflate(tolerance, tolerance);
        return (reach.Width <= tolerance * 3 || reach.Height <= tolerance * 3) && reach.Contains(point);
    }

    /// <summary>The traced outline in image pixels.</summary>
    public static IReadOnlyList<Point> TracedPoints(Annotation a)
    {
        var span = a.Span;
        var points = new List<Point>(a.Path.Count / 2);
        for (var i = 0; i + 1 < a.Path.Count; i += 2)
        {
            points.Add(new Point(span.X + a.Path[i] * span.Width, span.Y + a.Path[i + 1] * span.Height));
        }
        return points;
    }

    /// <summary>Stores a traced outline: the span becomes its box and the points go in relative to it.</summary>
    public static void SetTraced(Annotation a, IReadOnlyList<Point> points)
    {
        if (points.Count == 0) return;
        var left = points.Min(p => p.X);
        var top = points.Min(p => p.Y);
        var right = points.Max(p => p.X);
        var bottom = points.Max(p => p.Y);
        var width = Math.Max(right - left, 1);
        var height = Math.Max(bottom - top, 1);

        a.X1 = left;
        a.Y1 = top;
        a.X2 = left + width;
        a.Y2 = top + height;
        a.Path = [];
        foreach (var point in points)
        {
            a.Path.Add((point.X - left) / width);
            a.Path.Add((point.Y - top) / height);
        }
    }

    public static Point Turn(Point point, Point around, double degrees)
    {
        if (Math.Abs(degrees) < 0.01) return point;
        var radians = degrees * Math.PI / 180;
        var cos = Math.Cos(radians);
        var sin = Math.Sin(radians);
        var dx = point.X - around.X;
        var dy = point.Y - around.Y;
        return new Point(around.X + dx * cos - dy * sin, around.Y + dx * sin + dy * cos);
    }

    private static Geometry TracedGeometry(Annotation a, Rect span)
    {
        var points = TracedPoints(a);
        if (points.Count < 3) return new RectangleGeometry(span);
        var figure = new PathFigure { StartPoint = points[0], IsClosed = true, IsFilled = true };
        figure.Segments.Add(new PolyLineSegment(points.Skip(1).ToList(), isStroked: true));
        var path = new PathGeometry();
        path.Figures.Add(figure);
        return path;
    }
}
