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
    public void Replay_defaults_to_off_with_five_minutes_in_local_app_data()
    {
        var replay = new AppSettings().Recording.Replay;

        Assert.False(replay.AutoStart);
        Assert.Equal(5, replay.Minutes);
        Assert.Equal(ReplaySettings.DefaultFolder, replay.FolderOrDefault);
        Assert.Equal(new HotkeySetting(ModifierKeys.Control | ModifierKeys.Shift, Key.D4), replay.SaveHotkey);
    }

    [Fact]
    public void Replay_length_is_clamped_to_the_supported_range()
    {
        using var temp = new TempFolder();
        var path = Path.Combine(temp.Path, "settings.json");
        File.WriteAllText(path, """{ "Recording": { "Replay": { "AutoStart": true, "Minutes": 120, "Folder": "  " } } }""");

        var replay = new SettingsStore(path).Load().Recording.Replay;

        Assert.True(replay.AutoStart);
        Assert.Equal(ReplaySettings.MaxMinutes, replay.Minutes);
        Assert.Equal(TimeSpan.FromMinutes(30), replay.Retention);
        Assert.Null(replay.Folder);
    }

    [Fact]
    public void Replay_folder_round_trips()
    {
        using var temp = new TempFolder();
        var store = new SettingsStore(Path.Combine(temp.Path, "settings.json"));
        var settings = new AppSettings();
        settings.Recording.Replay.Folder = @"D:\replay";
        settings.Recording.Replay.Minutes = 10;

        store.Save(settings);

        Assert.Equal(@"D:\replay", store.Load().Recording.Replay.FolderOrDefault);
        Assert.Equal(10, store.Load().Recording.Replay.Minutes);
    }

    [Fact]
    public void Hotkey_label_is_human_readable()
    {
        Assert.Equal("Ctrl+Shift+2", HotkeySetting.Default.ToString());
        Assert.Equal("Alt+Win+F1", new HotkeySetting(ModifierKeys.Alt | ModifierKeys.Windows, Key.F1).ToString());
    }
}
