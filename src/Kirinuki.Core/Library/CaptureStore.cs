using System.Windows.Media.Imaging;

namespace Kirinuki.Core.Library;

public sealed record CaptureItem(string FullPath, DateTime CreatedAt)
{
    public string Name => Path.GetFileNameWithoutExtension(FullPath);
    public string FileName => Path.GetFileName(FullPath);
    public bool IsVideo => Path.GetExtension(FullPath).Equals(CaptureStore.VideoExtension, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// The work folder is the whole library: every PNG (still) and MP4 (recording) in it is a
/// capture. Sidecars — the pre-edit original, the edit document, video thumbnails — live in
/// a hidden ".kirinuki" subfolder next to them.
/// </summary>
public sealed class CaptureStore
{
    public const string SidecarFolderName = ".kirinuki";
    public const string ImageExtension = ".png";
    public const string VideoExtension = ".mp4";

    private readonly Func<DateTime> _clock;
    private readonly Action<string> _deleteFile;

    public CaptureStore(string folder, Func<DateTime>? clock = null, Action<string>? deleteFile = null)
    {
        Folder = folder;
        _clock = clock ?? (() => DateTime.Now);
        _deleteFile = deleteFile ?? File.Delete;
    }

    public string Folder { get; }

    private string SidecarFolder => Path.Combine(Folder, SidecarFolderName);

    public string OriginalPath(CaptureItem item) => Path.Combine(SidecarFolder, item.Name + ".original.png");

    public string EditPath(CaptureItem item) => Path.Combine(SidecarFolder, item.Name + ".edit.json");

    public string ThumbnailPath(CaptureItem item) => Path.Combine(SidecarFolder, item.Name + ".thumb.png");

    /// <summary>Path for a new recording, reserved before the encoder starts writing.</summary>
    public string NewVideoPath()
    {
        EnsureFolder();
        return UniquePath(Folder, _clock().ToString("yyyy-MM-dd_HHmmss"), VideoExtension);
    }

    /// <summary>Path for the trimmed copy of a video; the original is left alone.</summary>
    public string TrimmedVideoPath(CaptureItem item)
    {
        EnsureFolder();
        return UniquePath(Folder, item.Name + "_trim", VideoExtension);
    }

    public void EnsureFolder()
    {
        Directory.CreateDirectory(Folder);
        var sidecar = Directory.CreateDirectory(SidecarFolder);
        sidecar.Attributes |= FileAttributes.Hidden;
    }

    public CaptureItem Save(BitmapSource image)
    {
        EnsureFolder();
        var path = UniquePath(Folder, _clock().ToString("yyyy-MM-dd_HHmmss"), ".png");
        WritePng(image, path);
        return new CaptureItem(path, File.GetCreationTime(path));
    }

    /// <summary>Newest first.</summary>
    public IReadOnlyList<CaptureItem> List()
    {
        if (!Directory.Exists(Folder)) return [];
        return new DirectoryInfo(Folder)
            .EnumerateFiles()
            .Where(f => f.Extension.Equals(ImageExtension, StringComparison.OrdinalIgnoreCase) ||
                        f.Extension.Equals(VideoExtension, StringComparison.OrdinalIgnoreCase))
            .Select(f => new CaptureItem(f.FullName, f.CreationTime))
            .OrderByDescending(i => i.CreatedAt)
            .ThenByDescending(i => i.FileName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public void Delete(CaptureItem item)
    {
        foreach (var path in new[] { item.FullPath, OriginalPath(item), EditPath(item), ThumbnailPath(item) })
        {
            if (File.Exists(path)) _deleteFile(path);
        }
    }

    /// <summary>Copies the finished files to <paramref name="destination"/>; name clashes get a numeric suffix.</summary>
    public IReadOnlyList<string> Export(IEnumerable<CaptureItem> items, string destination)
    {
        Directory.CreateDirectory(destination);
        var written = new List<string>();
        foreach (var item in items)
        {
            var target = UniquePath(destination, item.Name, Path.GetExtension(item.FullPath));
            File.Copy(item.FullPath, target);
            written.Add(target);
        }
        return written;
    }

    public static string UniquePath(string folder, string baseName, string extension)
    {
        var path = Path.Combine(folder, baseName + extension);
        for (var n = 2; File.Exists(path); n++)
        {
            path = Path.Combine(folder, $"{baseName}_{n}{extension}");
        }
        return path;
    }

    /// <summary>
    /// Writes via a temp file so a failed write never leaves a half-written PNG behind.
    /// Overwrites keep the original creation time, which is what the history is ordered by.
    /// </summary>
    public static void WritePng(BitmapSource image, string path)
    {
        DateTime? createdAt = File.Exists(path) ? File.GetCreationTime(path) : null;
        var temp = path + ".tmp";
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using (var stream = File.Create(temp))
        {
            encoder.Save(stream);
        }
        File.Move(temp, path, overwrite: true);
        if (createdAt is { } time) File.SetCreationTime(path, time);
    }

    /// <summary>Loads fully into memory so the file is not locked afterwards.</summary>
    public static BitmapSource LoadBitmap(string path, int decodePixelWidth = 0)
    {
        using var stream = File.OpenRead(path);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.CreateOptions = BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile;
        if (decodePixelWidth > 0) image.DecodePixelWidth = decodePixelWidth;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }
}
