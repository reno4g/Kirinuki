using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using Kirinuki.Core.Library;
using Kirinuki.Recording;
using Kirinuki.Shell;

namespace Kirinuki.Views;

/// <summary>History row; the thumbnail decodes on a background thread the first time it is shown.</summary>
internal sealed class CaptureListItem : INotifyPropertyChanged
{
    private const int ThumbnailWidth = 480;

    private readonly CaptureStore _store;
    private ImageSource? _thumbnail;
    private bool _loading;
    private TimeSpan? _duration;

    public CaptureListItem(CaptureItem item, CaptureStore store)
    {
        Item = item;
        _store = store;
        Stamp = File.GetLastWriteTimeUtc(item.FullPath);
    }

    public CaptureItem Item { get; }

    /// <summary>Changes when the file is rewritten (e.g. after editing), which forces a fresh thumbnail.</summary>
    public DateTime Stamp { get; }

    public bool IsVideo => Item.IsVideo;

    public Visibility VideoBadgeVisibility => IsVideo ? Visibility.Visible : Visibility.Collapsed;

    public string Label => Item.CreatedAt.ToString("yyyy/MM/dd HH:mm:ss");

    /// <summary>Length of a recording, shown on its thumbnail once known.</summary>
    public string DurationLabel => _duration is { } duration ? $"{(int)duration.TotalMinutes}:{duration.Seconds:00}" : "";

    public ImageSource? Thumbnail => _thumbnail;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// Called once the row scrolls near the viewport. Not triggered by the binding itself,
    /// because the grid's WrapPanel creates every item up front.
    /// </summary>
    public void EnsureThumbnail()
    {
        if (_thumbnail is not null || _loading) return;
        _loading = true;
        _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        try
        {
            if (IsVideo) await LoadVideoAsync();
            else _thumbnail = await Task.Run(() => CaptureStore.LoadBitmap(Item.FullPath, ThumbnailWidth));
            Notify(nameof(Thumbnail));
        }
        catch (Exception e) when (e is IOException or FormatException or NotSupportedException or UnauthorizedAccessException or InvalidOperationException)
        {
            Log.Warn($"thumbnail failed: {Item.FullPath}: {e.Message}");
        }
    }

    /// <summary>
    /// Decoding a frame costs far more than reading a PNG, so the result is cached next to
    /// the recording and only rebuilt when it is missing.
    /// </summary>
    private async Task LoadVideoAsync()
    {
        var cachePath = _store.ThumbnailPath(Item);
        var (thumbnail, duration) = await Task.Run<(ImageSource?, TimeSpan?)>(() =>
        {
            var info = Mp4Probe.TryRead(Item.FullPath);
            if (File.Exists(cachePath))
            {
                return (CaptureStore.LoadBitmap(cachePath, ThumbnailWidth), info?.Duration);
            }
            var frame = Mp4Thumbnail.TryExtract(Item.FullPath);
            if (frame is null) return (null, info?.Duration);
            try
            {
                _store.EnsureFolder();
                CaptureStore.WritePng(Scale(frame, ThumbnailWidth), cachePath);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log.Warn($"thumbnail cache failed: {cachePath}: {e.Message}");
            }
            return (Scale(frame, ThumbnailWidth), info?.Duration);
        });

        _thumbnail = thumbnail;
        _duration = duration;
        Notify(nameof(DurationLabel));
    }

    private static System.Windows.Media.Imaging.BitmapSource Scale(System.Windows.Media.Imaging.BitmapSource source, int width)
    {
        if (source.PixelWidth <= width) return source;
        var scale = (double)width / source.PixelWidth;
        var scaled = new System.Windows.Media.Imaging.TransformedBitmap(source, new ScaleTransform(scale, scale));
        scaled.Freeze();
        return scaled;
    }

    private void Notify(string property) =>
        Application.Current?.Dispatcher.Invoke(() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property)));
}
