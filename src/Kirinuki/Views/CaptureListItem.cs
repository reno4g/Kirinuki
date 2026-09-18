using System.ComponentModel;
using System.Windows.Media;
using Kirinuki.Core.Library;
using Kirinuki.Shell;

namespace Kirinuki.Views;

/// <summary>History row; the thumbnail decodes on a background thread the first time it is shown.</summary>
internal sealed class CaptureListItem : INotifyPropertyChanged
{
    private ImageSource? _thumbnail;
    private bool _loading;

    public CaptureListItem(CaptureItem item)
    {
        Item = item;
        Stamp = File.GetLastWriteTimeUtc(item.FullPath);
    }

    public CaptureItem Item { get; }

    /// <summary>Changes when the file is rewritten (e.g. after editing), which forces a fresh thumbnail.</summary>
    public DateTime Stamp { get; }

    public string Label => Item.CreatedAt.ToString("yyyy/MM/dd HH:mm:ss");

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
            _thumbnail = await Task.Run(() => CaptureStore.LoadBitmap(Item.FullPath, decodePixelWidth: 480));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumbnail)));
        }
        catch (Exception e) when (e is IOException or FormatException or NotSupportedException or UnauthorizedAccessException or InvalidOperationException)
        {
            Log.Warn($"thumbnail failed: {Item.FullPath}: {e.Message}");
        }
    }
}
