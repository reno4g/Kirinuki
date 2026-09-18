using System.Windows.Input;
using Kirinuki.Core.Settings;

namespace Kirinuki.Core.Tests;

public class SettingsTests
{
    [Fact]
    public void Save_and_load_round_trip()
    {
        using var temp = new TempFolder();
        var store = new SettingsStore(Path.Combine(temp.Path, "a", "settings.json"));

        store.Save(new AppSettings { WorkFolder = @"D:\caps", Hotkey = new HotkeySetting(ModifierKeys.Alt, Key.S), View = HistoryView.Grid });
        var loaded = store.Load();

        Assert.Equal(@"D:\caps", loaded.WorkFolder);
        Assert.Equal(new HotkeySetting(ModifierKeys.Alt, Key.S), loaded.Hotkey);
        Assert.Equal(HistoryView.Grid, loaded.View);
    }

    [Fact]
    public void Settings_written_before_the_view_option_existed_default_to_list()
    {
        using var temp = new TempFolder();
        var path = Path.Combine(temp.Path, "settings.json");
        File.WriteAllText(path, """{ "WorkFolder": "D:\\caps" }""");

        Assert.Equal(HistoryView.List, new SettingsStore(path).Load().View);
    }

    [Fact]
    public void Missing_or_corrupt_file_gives_defaults()
    {
        using var temp = new TempFolder();
        var path = Path.Combine(temp.Path, "settings.json");
        Assert.Equal(AppSettings.DefaultWorkFolder, new SettingsStore(path).Load().WorkFolder);

        File.WriteAllText(path, "garbage");
        var loaded = new SettingsStore(path).Load();
        Assert.Equal(HotkeySetting.Default, loaded.Hotkey);
    }

    [Fact]
    public void Hotkey_label_is_human_readable()
    {
        Assert.Equal("Ctrl+Shift+2", HotkeySetting.Default.ToString());
        Assert.Equal("Alt+Win+F1", new HotkeySetting(ModifierKeys.Alt | ModifierKeys.Windows, Key.F1).ToString());
    }
}
