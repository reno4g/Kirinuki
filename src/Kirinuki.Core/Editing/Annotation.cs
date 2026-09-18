using System.Text.Json.Serialization;
using System.Windows;

namespace Kirinuki.Core.Editing;

public enum AnnotationKind { Arrow, Rectangle, Line, Text, Mosaic, Blur }

/// <summary>
/// One drawn item. Every kind is defined by two points in original-image pixel space
/// (text uses only the first as its top-left anchor), which keeps moving, handles and
/// serialization uniform across kinds.
/// </summary>
public sealed class Annotation
{
    public AnnotationKind Kind { get; set; }
    public double X1 { get; set; }
    public double Y1 { get; set; }
    public double X2 { get; set; }
    public double Y2 { get; set; }
    public string Color { get; set; } = AnnotationStyle.Colors[0];
    public int StrokeLevel { get; set; } = 1;
    public int TextSizeLevel { get; set; } = 1;
    public string Text { get; set; } = "";

    [JsonIgnore]
    public bool IsLineLike => Kind is AnnotationKind.Arrow or AnnotationKind.Line;
    [JsonIgnore]
    public bool IsEffect => Kind is AnnotationKind.Mosaic or AnnotationKind.Blur;

    [JsonIgnore]
    public Point P1 => new(X1, Y1);
    [JsonIgnore]
    public Point P2 => new(X2, Y2);

    /// <summary>Normalized rectangle spanned by the two points.</summary>
    [JsonIgnore]
    public Rect Span => new(P1, P2);

    public Annotation Clone() => (Annotation)MemberwiseClone();

    public void Offset(double dx, double dy)
    {
        X1 += dx; Y1 += dy; X2 += dx; Y2 += dy;
    }
}

public static class AnnotationStyle
{
    public static readonly string[] Colors = ["#E53935", "#FB8C00", "#FDD835", "#43A047", "#1E88E5", "#212121"];
    public static readonly double[] StrokeWidths = [3, 6, 10];
    public static readonly double[] TextSizes = [18, 28, 44];

    public static double StrokeWidth(int level) => StrokeWidths[Math.Clamp(level, 0, StrokeWidths.Length - 1)];
    public static double TextSize(int level) => TextSizes[Math.Clamp(level, 0, TextSizes.Length - 1)];
}

/// <summary>Integer pixel rectangle in original-image space.</summary>
public sealed record PixelRect(int X, int Y, int Width, int Height)
{
    public Int32Rect ToInt32Rect() => new(X, Y, Width, Height);

    public static PixelRect FromRect(Rect rect, int imageWidth, int imageHeight)
    {
        var x1 = (int)Math.Clamp(Math.Floor(rect.Left), 0, imageWidth);
        var y1 = (int)Math.Clamp(Math.Floor(rect.Top), 0, imageHeight);
        var x2 = (int)Math.Clamp(Math.Ceiling(rect.Right), 0, imageWidth);
        var y2 = (int)Math.Clamp(Math.Ceiling(rect.Bottom), 0, imageHeight);
        return new PixelRect(x1, y1, x2 - x1, y2 - y1);
    }

    [JsonIgnore]
    public bool IsEmpty => Width <= 0 || Height <= 0;
}

public sealed class EditDocument
{
    public int Version { get; set; } = 1;
    public PixelRect? Crop { get; set; }
    public List<Annotation> Annotations { get; set; } = [];

    public EditDocument Clone() => new()
    {
        Version = Version,
        Crop = Crop,
        Annotations = Annotations.Select(a => a.Clone()).ToList(),
    };

    /// <summary>The visible area: the crop if set, otherwise the whole image.</summary>
    public PixelRect VisibleArea(int imageWidth, int imageHeight)
    {
        var full = new PixelRect(0, 0, imageWidth, imageHeight);
        if (Crop is null) return full;
        var clipped = PixelRect.FromRect(new Rect(Crop.X, Crop.Y, Crop.Width, Crop.Height), imageWidth, imageHeight);
        return clipped.IsEmpty ? full : clipped;
    }
}
