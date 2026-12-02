using System.Diagnostics;
using System.Windows;
using Kirinuki.Capture;
using Kirinuki.Core.Library;
using Kirinuki.Core.Settings;
using Kirinuki.Shell;
using Kirinuki.Views;

namespace Kirinuki;

/// <summary>Owns the app-wide pieces: settings, library, tray, hotkey and the main window.</summary>
internal sealed class AppController
{
    private readonly App _app;
    private readonly SettingsStore _settingsStore = new(SettingsStore.DefaultPath);
    private const int CaptureHotkeyId = 0x4B31;
    private const int RecordHotkeyId = 0x4B32;
    private const int ReplaySaveHotkeyId = 0x4B33;

    private TrayIcon? _tray;
    private GlobalHotkey? _hotkey;
    private GlobalHotkey? _recordHotkey;
    private GlobalHotkey? _replaySaveHotkey;
    private MainWindow? _main;
    private bool _capturing;

    public AppController(App app) => _app = app;

    public AppSettings Settings { get; private set; } = new();
    public CaptureStore Store { get; private set; } = null!;
    public RecordingController Recording { get; private set; } = null!;
    public ReplayController Replay { get; private set; } = null!;

    public void Start()
    {
        Settings = _settingsStore.Load();
        Store = CreateStore(Settings.WorkFolder);

        // Segments from a crashed run are of no use now, and they are large.
        Kirinuki.Recording.ReplayRecorder.CleanLeftovers(Settings.Recording.Replay.FolderOrDefault);

        Replay = new ReplayController(() => Store, () => Settings.Recording);
        Replay.StateChanged += (_, _) =>
        {
            _tray?.SetReplay(Replay.IsRunning, Replay.BufferedFor);
            _main?.UpdateReplayState();
        };
        Replay.Buffered += (_, buffered) =>
        {
            _tray?.SetBuffered(buffered);
            _main?.UpdateReplayState();
        };
        Replay.Failed += (_, failure) => NotifyError(failure.Title, failure.Message);
        Replay.Saved += (_, item) =>
        {
            ShowMainWindow();
            _main!.ShowCaptured(item);
        };

        Recording = new RecordingController(() => Store, () => Settings.Recording, () => Replay.Session);
        Recording.StateChanged += (_, _) => _tray?.SetRecording(Recording.IsRecording);
        Recording.Elapsed += (_, elapsed) => _tray?.SetRecordingTime(elapsed);
        Recording.Failed += (_, failure) => NotifyError(failure.Title, failure.Message);
        Recording.Finished += (_, item) =>
        {
            ShowMainWindow();
            _main!.ShowCaptured(item);
        };

        _tray = new TrayIcon();
        _tray.CaptureRequested += (_, _) => _ = CaptureAsync();
        _tray.RecordRequested += (_, _) => Recording.Toggle();
        _tray.ReplayToggleRequested += (_, _) => ToggleReplay();
        _tray.ReplaySaveRequested += (_, _) => _ = Replay.SaveAsync();
        _tray.OpenRequested += (_, _) => ShowMainWindow();
        _tray.OpenFolderRequested += (_, _) => OpenWorkFolder();
        _tray.GuideRequested += (_, _) => ShowGuide();
        _tray.SettingsRequested += (_, _) => ShowSettings();
        _tray.ExitRequested += (_, _) => Exit();

        _hotkey = new GlobalHotkey(CaptureHotkeyId);
        _hotkey.Pressed += (_, _) => _ = CaptureAsync();
        _recordHotkey = new GlobalHotkey(RecordHotkeyId);
        _recordHotkey.Pressed += (_, _) => Recording.Toggle();
        _replaySaveHotkey = new GlobalHotkey(ReplaySaveHotkeyId);
        _replaySaveHotkey.Pressed += (_, _) => _ = Replay.SaveAsync();
        RegisterHotkey();

        ShowMainWindow();
        ShowGuideOnFirstRun();
        if (Settings.Recording.Replay.AutoStart) Replay.Start();
    }

    public void ShowMainWindow()
    {
        _main ??= new MainWindow(this);
        _main.ShowAndActivate();
    }

    public async Task CaptureAsync()
    {
        if (_capturing) return;
        _capturing = true;
        try
        {
            // Keep our own window out of the shot.
            var mainWasVisible = _main is { IsVisible: true, WindowState: not WindowState.Minimized };
            if (mainWasVisible)
            {
                _main!.Hide();
                await Task.Delay(200);
            }

            var image = await CaptureSession.RunAsync();
            if (image is null)
            {
                if (mainWasVisible) ShowMainWindow();
                return;
            }

            var copied = ClipboardHelper.TrySetImage(image);
            CaptureItem item;
            try
            {
                item = Store.Save(image);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log.Error($"save failed: {Store.Folder}", e);
                NotifyError("保存できませんでした",
                    (copied ? "画像はクリップボードにコピーされています。" : "") + "設定で作業フォルダを確認してください。");
                return;
            }

            if (!copied) NotifyError("コピーできませんでした", "クリップボードが使用中でした。画像は保存されています。");
            ShowMainWindow();
            _main!.ShowCaptured(item);
        }
        finally
        {
            _capturing = false;
        }
    }

    public void ShowSettings()
    {
        var window = new SettingsWindow(Settings) { Owner = _main is { IsVisible: true } ? _main : null };
        // Let the hotkey box receive the current combination instead of triggering a capture.
        _hotkey?.Unregister();
        _recordHotkey?.Unregister();
        _replaySaveHotkey?.Unregister();
        var accepted = window.ShowDialog() == true;
        if (accepted) ApplySettings(window.Result);
        RegisterHotkey();
    }

    public void SaveView(HistoryView view)
    {
        if (Settings.View == view) return;
        Settings.View = view;
        try
        {
            _settingsStore.Save(Settings);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"view setting not saved: {e.Message}");
        }
    }

    private void ApplySettings(AppSettings settings)
    {
        var before = Settings.Recording;
        Settings = settings;
        ApplyReplaySettings(before, settings.Recording);
        try
        {
            _settingsStore.Save(settings);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Error("settings save failed", e);
            NotifyError("設定を保存できませんでした", e.Message);
        }
        Store = CreateStore(settings.WorkFolder);
        _main?.Reload();
        _main?.UpdateReplayState();
    }

    /// <summary>
    /// Keeps the always-on buffer in step with changed settings: the length can be applied
    /// as it runs, but a different monitor, folder or quality needs a fresh capture.
    /// </summary>
    /// <summary>
    /// Turns the always-on buffer on or off, unless a manual recording is sharing its
    /// capture — stopping it then would cut that recording short.
    /// </summary>
    public void ToggleReplay()
    {
        if (Replay.IsRunning && Recording.IsRecording)
        {
            NotifyError("録画中は常時録画を止められません", "先に録画を停止してください。");
            _main?.UpdateReplayState();
            return;
        }
        Replay.Toggle();
    }

    private void ApplyReplaySettings(RecordingSettings before, RecordingSettings after)
    {
        if (!Replay.IsRunning) return;
        var needsRestart = before.MonitorDeviceName != after.MonitorDeviceName ||
                           before.Quality != after.Quality ||
                           before.Fps != after.Fps ||
                           before.CaptureAudio != after.CaptureAudio ||
                           !string.Equals(before.Replay.FolderOrDefault, after.Replay.FolderOrDefault,
                               StringComparison.OrdinalIgnoreCase);
        if (needsRestart && Recording.IsRecording)
        {
            // Restarting would cut the recording that shares this capture; the new
            // settings apply the next time the buffer starts.
            Log.Info("replay settings deferred: recording in progress");
        }
        else if (needsRestart)
        {
            Replay.Stop();
            Replay.Start();
            return;
        }
        Replay.ApplyRetention(after.Replay.Retention);
    }

    private void RegisterHotkey()
    {
        if (_hotkey is null || _recordHotkey is null || _replaySaveHotkey is null || _tray is null) return;
        var captureOk = _hotkey.Register(Settings.Hotkey);
        var recordOk = _recordHotkey.Register(Settings.Recording.Hotkey);
        var replayOk = _replaySaveHotkey.Register(Settings.Recording.Replay.SaveHotkey);
        _tray.SetHotkeyLabels(captureOk ? Settings.Hotkey.ToString() : null,
                              recordOk ? Settings.Recording.Hotkey.ToString() : null,
                              replayOk ? Settings.Recording.Replay.SaveHotkey.ToString() : null);

        var taken = new List<string>();
        if (!captureOk) taken.Add($"撮影 ({Settings.Hotkey})");
        if (!recordOk) taken.Add($"録画 ({Settings.Recording.Hotkey})");
        if (!replayOk) taken.Add($"直近を保存 ({Settings.Recording.Replay.SaveHotkey})");
        if (taken.Count == 0) return;

        Log.Warn($"hotkeys unavailable: {string.Join(", ", taken)}");
        NotifyError("ホットキーを登録できませんでした",
            $"{string.Join("と", taken)} は他のアプリが使用中です。設定で別のキーを選んでください。トレイのメニューからは操作できます。");
    }

    /// <summary>Opens the guide that ships with the app, in the machine's PDF reader.</summary>
    public void ShowGuide()
    {
        if (UserGuide.TryOpen()) return;
        NotifyError("使い方を開けませんでした", $"{UserGuide.Path} を開けるアプリが見つかりませんでした。");
    }

    /// <summary>
    /// After installing, the guide opens by itself once. The version it was shown for is
    /// remembered, so it never opens again on its own.
    /// </summary>
    private void ShowGuideOnFirstRun()
    {
        if (!string.IsNullOrEmpty(Settings.GuideSeenVersion)) return;
        Settings.GuideSeenVersion = typeof(AppController).Assembly.GetName().Version?.ToString() ?? "1";
        try
        {
            _settingsStore.Save(Settings);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Not worth bothering anyone about: at worst the guide opens once more.
            Log.Warn($"guide flag not saved: {e.Message}");
        }
        if (UserGuide.TryOpen()) Log.Info("guide opened on first run");
    }

    public void OpenWorkFolder()
    {
        try
        {
            Store.EnsureFolder();
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{Store.Folder}\"") { UseShellExecute = true });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            NotifyError("フォルダを開けませんでした", e.Message);
        }
    }

    public void NotifyError(string title, string message) => _tray?.Notify(title, message, warning: true);

    public void Exit()
    {
        // Stop first so a recording in progress is finalized into a playable file.
        Recording?.Stop();
        Recording?.Dispose();
        Replay?.Dispose();
        _hotkey?.Dispose();
        _recordHotkey?.Dispose();
        _replaySaveHotkey?.Dispose();
        _tray?.Dispose();
        _app.Shutdown();
    }

    private static CaptureStore CreateStore(string folder) => new(folder, deleteFile: RecycleBin.Send);
}

internal static class RecycleBin
{
    public static void Send(string path) =>
        Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path,
            Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
            Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
}
