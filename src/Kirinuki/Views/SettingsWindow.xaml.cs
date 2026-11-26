using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Kirinuki.Core.Recording;
using Kirinuki.Core.Settings;
using Kirinuki.Recording;
using Microsoft.Win32;

namespace Kirinuki.Views;

internal partial class SettingsWindow : Window
{
    private static readonly int[] ReplayMinuteChoices = [1, 2, 3, 5, 10, 15, 20, 30];

    private readonly AppSettings _current;
    private HotkeySetting _hotkey;
    private HotkeySetting _recordHotkey;
    private HotkeySetting _replayHotkey;

    public SettingsWindow(AppSettings current)
    {
        InitializeComponent();
        _current = current;
        FolderBox.Text = current.WorkFolder;
        _hotkey = current.Hotkey;
        _recordHotkey = current.Recording.Hotkey;
        _replayHotkey = current.Recording.Replay.SaveHotkey;
        HotkeyBox.Text = _hotkey.ToString();
        RecordHotkeyBox.Text = _recordHotkey.ToString();
        ReplayHotkeyBox.Text = _replayHotkey.ToString();

        MonitorBox.ItemsSource = MonitorList.All();
        MonitorBox.SelectedItem = MonitorList.Resolve(current.Recording.MonitorDeviceName);

        QualityBox.ItemsSource = new[]
        {
            new Choice<VideoQuality>(VideoQuality.High, "高画質"),
            new Choice<VideoQuality>(VideoQuality.Standard, "標準"),
            new Choice<VideoQuality>(VideoQuality.Scaled, "半分に縮小（軽い）"),
        };
        QualityBox.DisplayMemberPath = nameof(Choice<VideoQuality>.Label);
        QualityBox.SelectedIndex = Array.FindIndex((Choice<VideoQuality>[])QualityBox.ItemsSource,
            c => c.Value == current.Recording.Quality);

        FpsBox.ItemsSource = new[] { new Choice<int>(30, "30 fps（標準）"), new Choice<int>(60, "60 fps（なめらか）") };
        FpsBox.DisplayMemberPath = nameof(Choice<int>.Label);
        FpsBox.SelectedIndex = current.Recording.Fps == 60 ? 1 : 0;

        AudioCheck.IsChecked = current.Recording.CaptureAudio;

        var replay = current.Recording.Replay;
        ReplayMinutesBox.ItemsSource = ReplayMinuteChoices.Select(m => new Choice<int>(m, $"{m} 分")).ToList();
        ReplayMinutesBox.DisplayMemberPath = nameof(Choice<int>.Label);
        ReplayMinutesBox.SelectedIndex = Math.Max(0, Array.IndexOf(ReplayMinuteChoices, replay.Minutes));
        ReplayFolderBox.Text = replay.FolderOrDefault;
        ReplayAutoStartCheck.IsChecked = replay.AutoStart;

        Result = current;
        UpdateSizeHint();
    }

    public AppSettings Result { get; private set; }

    private sealed record Choice<T>(T Value, string Label);

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "作業フォルダを選択" };
        if (Directory.Exists(FolderBox.Text)) dialog.InitialDirectory = FolderBox.Text;
        if (dialog.ShowDialog(this) == true) FolderBox.Text = dialog.FolderName;
    }

    private void BrowseReplay_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "常時録画の一時フォルダを選択" };
        if (Directory.Exists(ReplayFolderBox.Text)) dialog.InitialDirectory = ReplayFolderBox.Text;
        if (dialog.ShowDialog(this) == true) ReplayFolderBox.Text = dialog.FolderName;
    }

    private void HotkeyBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        e.Handled = true;
        if (sender is not TextBox box) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt
            or Key.LWin or Key.RWin or Key.Tab or Key.Escape) return;

        var modifiers = Keyboard.Modifiers;
        var isFunctionKey = key is >= Key.F1 and <= Key.F24 or Key.PrintScreen;
        if (modifiers == ModifierKeys.None && !isFunctionKey)
        {
            HotkeyError.Text = "Ctrl / Shift / Alt / Win のどれかと組み合わせてください（F キーと PrintScreen は単独でも可）。";
            return;
        }

        var hotkey = new HotkeySetting(modifiers, key);
        var slot = (string)box.Tag;
        // Two identical hotkeys would make one of them unusable.
        var others = new[] { ("Capture", _hotkey), ("Record", _recordHotkey), ("Replay", _replayHotkey) }
            .Where(other => other.Item1 != slot);
        if (others.Any(other => other.Item2 == hotkey))
        {
            HotkeyError.Text = "撮影・録画・直近を保存に同じキーは設定できません。";
            return;
        }

        HotkeyError.Text = "";
        switch (slot)
        {
            case "Record":
                _recordHotkey = hotkey;
                break;
            case "Replay":
                _replayHotkey = hotkey;
                break;
            default:
                _hotkey = hotkey;
                break;
        }
        box.Text = hotkey.ToString();
    }

    private void ResetHotkey_Click(object sender, RoutedEventArgs e)
    {
        _hotkey = HotkeySetting.Default;
        HotkeyBox.Text = _hotkey.ToString();
        HotkeyError.Text = "";
    }

    private void ResetRecordHotkey_Click(object sender, RoutedEventArgs e)
    {
        _recordHotkey = RecordingSettings.DefaultHotkey;
        RecordHotkeyBox.Text = _recordHotkey.ToString();
        HotkeyError.Text = "";
    }

    private void ResetReplayHotkey_Click(object sender, RoutedEventArgs e)
    {
        _replayHotkey = ReplaySettings.DefaultSaveHotkey;
        ReplayHotkeyBox.Text = _replayHotkey.ToString();
        HotkeyError.Text = "";
    }

    private void Quality_Changed(object sender, SelectionChangedEventArgs e) => UpdateSizeHint();

    /// <summary>Shows what the chosen quality costs on the selected monitor.</summary>
    private void UpdateSizeHint()
    {
        if (!IsLoaded && SizeHint is null) return;
        if (MonitorBox?.SelectedItem is not MonitorInfo monitor ||
            QualityBox?.SelectedItem is not Choice<VideoQuality> quality ||
            FpsBox?.SelectedItem is not Choice<int> fps)
        {
            return;
        }
        if (monitor.Width <= 0) return;

        var format = VideoFormatPlanner.Plan(monitor.Width, monitor.Height, quality.Value, fps.Value);
        var note = format.Width < monitor.Width ? $"（{format.Width} × {format.Height} に縮小）" : "";
        SizeHint.Text = $"おおよそ {format.MegabytesPerMinute:0} MB/分 {note}";

        if (ReplaySizeHint is null || ReplayMinutesBox?.SelectedItem is not Choice<int> minutes) return;
        var buffer = format.MegabytesPerMinute * minutes.Value;
        var size = buffer < 1024 ? $"{buffer:0} MB" : $"{buffer / 1024.0:0.0} GB";
        ReplaySizeHint.Text = $"一時フォルダをおおよそ {size} 使います（{minutes.Value} 分ぶん）。" +
                              "空き容量が 5GB を下回ると常時録画は自動で止まります。";
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!TryPrepareFolder(FolderBox.Text, "作業フォルダ", out var folder)) return;
        if (!TryPrepareFolder(ReplayFolderBox.Text, "常時録画の一時フォルダ", out var replayFolder)) return;

        var minutes = (ReplayMinutesBox.SelectedItem as Choice<int>)?.Value ?? 5;
        Result = new AppSettings
        {
            WorkFolder = folder,
            Hotkey = _hotkey,
            View = _current.View,
            Recording = new RecordingSettings
            {
                Hotkey = _recordHotkey,
                MonitorDeviceName = (MonitorBox.SelectedItem as MonitorInfo)?.DeviceName,
                Quality = (QualityBox.SelectedItem as Choice<VideoQuality>)?.Value ?? VideoQuality.Standard,
                Fps = (FpsBox.SelectedItem as Choice<int>)?.Value ?? 30,
                CaptureAudio = AudioCheck.IsChecked == true,
                Replay = new ReplaySettings
                {
                    AutoStart = ReplayAutoStartCheck.IsChecked == true,
                    Minutes = minutes,
                    // The default stays a default, so it follows the user profile.
                    Folder = string.Equals(replayFolder, ReplaySettings.DefaultFolder, StringComparison.OrdinalIgnoreCase)
                        ? null
                        : replayFolder,
                    SaveHotkey = _replayHotkey,
                },
            },
        };
        DialogResult = true;
    }

    private bool TryPrepareFolder(string input, string label, out string folder)
    {
        folder = input.Trim();
        if (folder.Length == 0 || !Path.IsPathFullyQualified(folder))
        {
            MessageBox.Show(this, $"{label}はフルパスで指定してください。", "Kirinuki", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        try
        {
            Directory.CreateDirectory(folder);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            MessageBox.Show(this, $"この{label}は使えません。\n{ex.Message}", "Kirinuki", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
    }
}
