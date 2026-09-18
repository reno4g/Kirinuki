using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Kirinuki.Shell;

namespace Kirinuki.Capture;

internal static class ScreenCapture
{
    /// <summary>Copies a rectangle of the desktop (physical pixels, virtual-screen coordinates).</summary>
    public static BitmapSource Grab(System.Drawing.Rectangle bounds)
    {
        var screenDc = Native.GetDC(IntPtr.Zero);
        var memoryDc = Native.CreateCompatibleDC(screenDc);
        var bitmap = Native.CreateCompatibleBitmap(screenDc, bounds.Width, bounds.Height);
        var previous = Native.SelectObject(memoryDc, bitmap);
        try
        {
            Native.BitBlt(memoryDc, 0, 0, bounds.Width, bounds.Height, screenDc, bounds.X, bounds.Y, Native.SRCCOPY | Native.CAPTUREBLT);
            Native.SelectObject(memoryDc, previous);
            var source = Imaging.CreateBitmapSourceFromHBitmap(bitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        finally
        {
            Native.DeleteObject(bitmap);
            Native.DeleteDC(memoryDc);
            Native.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }
}
