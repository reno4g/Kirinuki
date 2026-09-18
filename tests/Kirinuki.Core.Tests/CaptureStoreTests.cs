using System.Windows.Media;
using Kirinuki.Core.Library;

namespace Kirinuki.Core.Tests;

public class CaptureStoreTests
{
    private static readonly DateTime Noon = new(2026, 9, 19, 12, 34, 56);

    [Fact]
    public void Save_names_file_by_timestamp_and_adds_suffix_on_clash()
    {
        using var temp = new TempFolder();
        var store = new CaptureStore(temp.Path, () => Noon);
        var image = TestImages.Solid(4, 4, Colors.Red);

        var first = store.Save(image);
        var second = store.Save(image);

        Assert.Equal("2026-09-19_123456.png", first.FileName);
        Assert.Equal("2026-09-19_123456_2.png", second.FileName);
        Assert.True(File.Exists(first.FullPath));
        Assert.False(File.Exists(first.FullPath + ".tmp"));
    }

    [Fact]
    public void Saved_png_round_trips_pixels()
    {
        using var temp = new TempFolder();
        var store = new CaptureStore(temp.Path, () => Noon);

        var item = store.Save(TestImages.Solid(3, 2, Colors.Blue));
        var loaded = CaptureStore.LoadBitmap(item.FullPath);

        Assert.Equal(3, loaded.PixelWidth);
        Assert.Equal(2, loaded.PixelHeight);
        Assert.Equal(Colors.Blue, TestImages.PixelAt(loaded, 1, 1));
    }

    [Fact]
    public void Overwriting_keeps_creation_time_so_history_order_is_stable()
    {
        using var temp = new TempFolder();
        var store = new CaptureStore(temp.Path, () => Noon);
        var item = store.Save(TestImages.Solid(2, 2, Colors.Red));
        File.SetCreationTime(item.FullPath, Noon.AddDays(-1));

        CaptureStore.WritePng(TestImages.Solid(5, 5, Colors.Blue), item.FullPath);

        Assert.Equal(Noon.AddDays(-1), File.GetCreationTime(item.FullPath));
        Assert.Equal(5, CaptureStore.LoadBitmap(item.FullPath).PixelWidth);
    }

    [Fact]
    public void Save_creates_hidden_sidecar_folder()
    {
        using var temp = new TempFolder();
        var folder = Path.Combine(temp.Path, "nested", "work");
        new CaptureStore(folder, () => Noon).Save(TestImages.Solid(2, 2, Colors.Red));

        var sidecar = new DirectoryInfo(Path.Combine(folder, CaptureStore.SidecarFolderName));
        Assert.True(sidecar.Exists);
        Assert.True(sidecar.Attributes.HasFlag(FileAttributes.Hidden));
    }

    [Fact]
    public void List_returns_pngs_newest_first_and_ignores_sidecars_and_other_files()
    {
        using var temp = new TempFolder();
        var store = new CaptureStore(temp.Path);
        store.EnsureFolder();
        var older = Path.Combine(temp.Path, "b.png");
        var newer = Path.Combine(temp.Path, "a.png");
        File.WriteAllBytes(older, []);
        File.WriteAllBytes(newer, []);
        File.SetCreationTime(older, Noon.AddMinutes(-5));
        File.SetCreationTime(newer, Noon);
        File.WriteAllText(Path.Combine(temp.Path, "notes.txt"), "");
        File.WriteAllBytes(Path.Combine(temp.Path, CaptureStore.SidecarFolderName, "a.original.png"), []);

        var names = store.List().Select(i => i.FileName).ToList();

        Assert.Equal(["a.png", "b.png"], names);
    }

    [Fact]
    public void List_of_missing_folder_is_empty()
    {
        using var temp = new TempFolder();
        Assert.Empty(new CaptureStore(Path.Combine(temp.Path, "missing")).List());
    }

    [Fact]
    public void Delete_removes_png_and_its_sidecars_through_the_delete_callback()
    {
        using var temp = new TempFolder();
        var deleted = new List<string>();
        var store = new CaptureStore(temp.Path, () => Noon, path => { deleted.Add(Path.GetFileName(path)); File.Delete(path); });
        var item = store.Save(TestImages.Solid(2, 2, Colors.Red));
        File.WriteAllBytes(store.OriginalPath(item), []);
        File.WriteAllText(store.EditPath(item), "{}");

        store.Delete(item);

        Assert.Equal(["2026-09-19_123456.png", "2026-09-19_123456.original.png", "2026-09-19_123456.edit.json"], deleted);
        Assert.False(File.Exists(item.FullPath));
    }

    [Fact]
    public void Export_copies_pngs_and_suffixes_existing_names()
    {
        using var temp = new TempFolder();
        var store = new CaptureStore(Path.Combine(temp.Path, "work"), () => Noon);
        var item = store.Save(TestImages.Solid(2, 2, Colors.Red));
        var destination = Path.Combine(temp.Path, "out");
        Directory.CreateDirectory(destination);
        File.WriteAllBytes(Path.Combine(destination, item.FileName), []);

        var written = store.Export([item], destination);

        Assert.Equal([Path.Combine(destination, "2026-09-19_123456_2.png")], written);
        Assert.Equal(new FileInfo(item.FullPath).Length, new FileInfo(written[0]).Length);
    }
}
