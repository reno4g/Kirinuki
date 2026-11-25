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

    private TrayIcon? _tray;
    private GlobalHotkey? _hotkey;
    private GlobalHotkey? _recordHotkey;
    private MainWindow? _main;
    private bool _capturing;

    public AppController(App app) => _app = app;

    public AppSettings Settings { get; private set; } = new();
    public CaptureStore Store { get; private set; } = null!;
    public RecordingController Recording { get; private set; } = null!;

    public void Start()
    {
        Settings = _settingsStore.Load();
        Store = CreateStore(Settings.WorkFolder);

        Recording = new RecordingController(() => Store, () => Settings.Recording);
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
        _tray.OpenRequested += (_, _) => ShowMainWindow();
        _tray.OpenFolderRequested += (_, _) => OpenWorkFolder();
        _tray.SettingsRequested += (_, _) => ShowSettings();
        _tray.ExitRequested += (_, _) => Exit();

        _hotkey = new GlobalHotkey(CaptureHotkeyId);
        _hotkey.Pressed += (_, _) => _ = CaptureAsync();
        _recordHotkey = new GlobalHotkey(RecordHotkeyId);
        _recordHotkey.Pressed += (_, _) => Recording.Toggle();
        RegisterHotkey();

        ShowMainWindow();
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
        Settings = settings;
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
    }

    private void RegisterHotkey()
    {
        if (_hotkey is null || _recordHotkey is null || _tray is null) return;
        var captureOk = _hotkey.Register(Settings.Hotkey);
        var recordOk = _recordHotkey.Register(Settings.Recording.Hotkey);
        _tray.SetHotkeyLabels(captureOk ? Settings.Hotkey.ToString() : null,
                              recordOk ? Settings.Recording.Hotkey.ToString() : null);

        var taken = new List<string>();
        if (!captureOk) taken.Add($"撮影 ({Settings.Hotkey})");
        if (!recordOk) taken.Add($"録画 ({Settings.Recording.Hotkey})");
        if (taken.Count == 0) return;

        Log.Warn($"hotkeys unavailable: {string.Join(", ", taken)}");
        NotifyError("ホットキーを登録できませんでした",
            $"{string.Join("と", taken)} は他のアプリが使用中です。設定で別のキーを選んでください。トレイのメニューからは操作できます。");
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
        _hotkey?.Dispose();
        _recordHotkey?.Dispose();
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
