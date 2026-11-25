using System.Windows.Media;
using Kirinuki.Core.Library;

namespace Kirinuki.Core.Tests;

public class CaptureStoreVideoTests
{
    private static readonly DateTime Noon = new(2026, 11, 26, 10, 30, 0);

    private static CaptureStore Store(string folder) => new(folder, () => Noon);

    [Fact]
    public void History_mixes_images_and_videos_newest_first()
    {
        using var temp = new TempFolder();
        var store = Store(temp.Path);
        store.EnsureFolder();
        WriteFile(temp.Path, "shot.png", Noon.AddMinutes(-2));
        WriteFile(temp.Path, "clip.mp4", Noon);
        WriteFile(temp.Path, "notes.txt", Noon);

        var items = store.List();

        Assert.Equal(["clip.mp4", "shot.png"], items.Select(i => i.FileName));
        Assert.Equal([true, false], items.Select(i => i.IsVideo));
    }

    [Fact]
    public void New_video_path_is_timestamped_and_unique()
    {
        using var temp = new TempFolder();
        var store = Store(temp.Path);

        var first = store.NewVideoPath();
        File.WriteAllBytes(first, []);
        var second = store.NewVideoPath();

        Assert.Equal("2026-11-26_103000.mp4", Path.GetFileName(first));
        Assert.Equal("2026-11-26_103000_2.mp4", Path.GetFileName(second));
    }

    [Fact]
    public void Trimmed_path_keeps_the_original_name_and_adds_a_suffix()
    {
        using var temp = new TempFolder();
        var store = Store(temp.Path);
        var source = new CaptureItem(Path.Combine(temp.Path, "2026-11-26_103000.mp4"), Noon);

        var trimmed = store.TrimmedVideoPath(source);

        Assert.Equal("2026-11-26_103000_trim.mp4", Path.GetFileName(trimmed));
    }

    [Fact]
    public void Export_keeps_each_items_own_extension()
    {
        using var temp = new TempFolder();
        var store = Store(Path.Combine(temp.Path, "work"));
        store.EnsureFolder();
        var image = WriteFile(store.Folder, "shot.png", Noon);
        var video = WriteFile(store.Folder, "clip.mp4", Noon);
        var destination = Path.Combine(temp.Path, "out");

        var written = store.Export([image, video], destination);

        Assert.Equal(["shot.png", "clip.mp4"], written.Select(Path.GetFileName));
    }

    [Fact]
    public void Deleting_a_video_also_removes_its_thumbnail()
    {
        using var temp = new TempFolder();
        var deleted = new List<string>();
        var store = new CaptureStore(temp.Path, () => Noon, path => { deleted.Add(Path.GetFileName(path)); File.Delete(path); });
        store.EnsureFolder();
        var video = WriteFile(temp.Path, "clip.mp4", Noon);
        File.WriteAllBytes(store.ThumbnailPath(video), []);

        store.Delete(video);

        Assert.Equal(["clip.mp4", "clip.thumb.png"], deleted);
    }

    private static CaptureItem WriteFile(string folder, string name, DateTime created)
    {
        var path = Path.Combine(folder, name);
        File.WriteAllBytes(path, [1, 2, 3]);
        File.SetCreationTime(path, created);
        return new CaptureItem(path, created);
    }
}
