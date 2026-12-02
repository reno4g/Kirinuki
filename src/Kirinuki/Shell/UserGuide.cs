using System.Diagnostics;

namespace Kirinuki.Shell;

/// <summary>
/// The guide that ships with the app, as a PDF beside the exe. It opens in whatever the
/// machine uses for PDFs, so there is nothing to read it with inside Kirinuki.
/// </summary>
internal static class UserGuide
{
    public const string FileName = "Kirinuki-guide.pdf";

    public static string Path => System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", FileName);

    public static bool Exists => File.Exists(Path);

    /// <summary>Opens the guide. Returns false when it is missing or nothing can show it.</summary>
    public static bool TryOpen()
    {
        if (!Exists)
        {
            Log.Warn($"guide missing: {Path}");
            return false;
        }
        try
        {
            Process.Start(new ProcessStartInfo(Path) { UseShellExecute = true });
            return true;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException)
        {
            Log.Error("guide could not be opened", e);
            return false;
        }
    }
}
