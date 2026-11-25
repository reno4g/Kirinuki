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

        return TrySet(data, "image");
    }

    /// <summary>
    /// Puts the file itself on the clipboard, which is how a video reaches Explorer, a chat
    /// window or a mail client (an MP4 has no "paste the video" clipboard form).
    /// </summary>
    public static bool TrySetFile(string path)
    {
        var data = new DataObject();
        var files = new System.Collections.Specialized.StringCollection { path };
        data.SetFileDropList(files);
        data.SetText(path);
        return TrySet(data, "file");
    }

    private static bool TrySet(DataObject data, string what)
    {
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
        Log.Warn($"clipboard stayed locked; {what} not copied");
        return false;
    }
}
