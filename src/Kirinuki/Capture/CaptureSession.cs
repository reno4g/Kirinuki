using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Kirinuki.Shell;
using WinForms = System.Windows.Forms;

namespace Kirinuki.Capture;

internal static class CaptureSession
{
    /// <summary>
    /// Freezes every monitor, lets the user drag a region on one of them and returns it,
    /// or null when cancelled.
    /// </summary>
    public static Task<BitmapSource?> RunAsync()
    {
        var result = new TaskCompletionSource<BitmapSource?>();
        var overlays = WinForms.Screen.AllScreens
            .Select(screen => new SelectionOverlay(screen.Bounds, ScreenCapture.Grab(screen.Bounds)))
            .ToList();

        void Finish(object? sender, BitmapSource? image)
        {
            if (!result.TrySetResult(image)) return;
            foreach (var overlay in overlays) overlay.Close();
        }

        foreach (var overlay in overlays)
        {
            overlay.Finished += Finish;
            overlay.Show();
        }

        // Keyboard focus (for Esc) goes to the monitor under the cursor.
        Native.GetCursorPos(out var cursor);
        var active = overlays.FirstOrDefault(o => o.ContainsScreenPoint(cursor.X, cursor.Y)) ?? overlays[0];
        active.Activate();
        Native.SetForegroundWindow(new WindowInteropHelper(active).Handle);
        active.Focus();

        return result.Task;
    }
}
