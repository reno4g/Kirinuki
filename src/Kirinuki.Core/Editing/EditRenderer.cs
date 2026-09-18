using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Kirinuki.Core.Editing;

public static class EditRenderer
{
    /// <summary>Flattens the original plus the edit document into the finished image.</summary>
    public static BitmapSource Render(BitmapSource original, EditDocument document)
    {
        var area = document.VisibleArea(original.PixelWidth, original.PixelHeight);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushTransform(new TranslateTransform(-area.X, -area.Y));
            AnnotationPainter.Paint(dc, original, document.Annotations);
            dc.Pop();
        }
        var bitmap = new RenderTargetBitmap(area.Width, area.Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }
}
