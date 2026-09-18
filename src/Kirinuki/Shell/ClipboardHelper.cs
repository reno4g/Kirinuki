using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media.Imaging;

namespace Kirinuki.Shell;

internal static class ClipboardHelper
{
    /// <summary>
    /// Puts the image on the clipboard as both a bitmap and "PNG" (browsers and chat apps
    /// prefer the latter). Retries because other apps briefly lock the clipboard.
    /// </summary>
    public static bool TrySetImage(BitmapSource image)
    {
        var data = new DataObject();
        data.SetImage(image);
        var png = new MemoryStream();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        encoder.Save(png);
        data.SetData("PNG", png, autoConvert: false);

        for (var attempt = 0; attempt < 6; attempt++)
        {
            try
            {
                Clipboard.SetDataObject(data, copy: true);
                return true;
            }
            catch (COMException)
            {
                Thread.Sleep(60);
            }
        }
        Log.Warn("clipboard stayed locked; image not copied");
        return false;
    }
}
