using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Kirinuki.Core.Library;
using Kirinuki.Core.Settings;
using Kirinuki.Shell;
using Microsoft.Win32;

namespace Kirinuki.Views;

internal partial class MainWindow : Window
{
    private readonly AppController _controller;
    private List<CaptureListItem> _items = [];
    private HistoryView _view;
    private Point? _dragStart;
    private string? _lastExportFolder;
    private bool _thumbnailPassQueued;
    private bool _syncingReplay;

    public MainWindow(AppController controller)
    {
        _controller = controller;
        InitializeComponent();
        Editor.Finished += Editor_Finished;
        VideoEditor.Finished += VideoEditor_Finished;
        Activated += (_, _) => { if (!Editor.IsOpen && !VideoEditor.IsOpen) Reload(); };
        controller.Recording.StateChanged += (_, _) => UpdateRecordingState();
        controller.Recording.Elapsed += (_, elapsed) => RecordText.Text = $"停止 ({elapsed:m\\:ss})";
        Reload();
        SetView(controller.Settings.View, remember: false);
        UpdateRecordingState();
        UpdateReplayState();
    }

    public string CaptureTooltip => $"範囲を選んで撮影 ({_controller.Settings.Hotkey})";

    public string RecordTooltip => $"画面を録画 ({_controller.Settings.Recording.Hotkey})";

    /// <summary>The list the user is looking at; selection lives here and is copied on switch.</summary>
    private ListBox ActiveList => _view == HistoryView.Grid ? GridList : HistoryList;

    private CaptureListItem? Current => ActiveList.SelectedItem as CaptureListItem;

    private IReadOnlyList<CaptureItem> SelectedItems =>
        ActiveList.SelectedItems.Cast<CaptureListItem>().Select(i => i.Item).ToList();

    public void ShowAndActivate()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        // Windows blocks focus stealing from a background app; a topmost flip brings us forward anyway.
        Topmost = true;
        Topmost = false;
        Focus();
    }

    /// <summary>A fresh capture is shown large, even when browsing the grid.</summary>
    public void ShowCaptured(CaptureItem item)
    {
        SetView(HistoryView.List, remember: false);
        Reload(select: item);
    }

    /// <summary>Re-reads the work folder, keeping the selection (or selecting <paramref name="select"/>).</summary>
    public void Reload(CaptureItem? select = null)
    {
        var store = _controller.Store;
        FolderText.Text = store.Folder;
        var fresh = store.List().Select(c => new CaptureListItem(c, store)).ToList();

        var unchanged = select is null && fresh.Count == _items.Count &&
                        fresh.Zip(_items).All(p => p.First.Item.FullPath == p.Second.Item.FullPath && p.First.Stamp == p.Second.Stamp);
        if (!unchanged)
        {
            var keep = select is not null
                ? new HashSet<string> { select.FullPath }
                : SelectedItems.Select(i => i.FullPath).ToHashSet();
            _items = fresh;
            HistoryList.ItemsSource = _items;
            GridList.ItemsSource = _items;
            var list = ActiveList;
            foreach (var item in _items.Where(i => keep.Contains(i.Item.FullPath)))
            {
                list.SelectedItems.Add(item);
            }
            if (list.SelectedItems.Count == 0 && _items.Count > 0) list.SelectedIndex = 0;
            if (list.SelectedItem is not null) list.ScrollIntoView(list.SelectedItem);
            UpdateViewer();
            QueueThumbnailPass();
        }

        var empty = _items.Count == 0
            ? $"まだキャプチャがありません\n{_controller.Settings.Hotkey} か「撮影」で\n画面の一部を撮れます"
            : "";
        EmptyText.Text = empty;
        GridEmptyText.Text = empty;
    }

    // ---- list / grid ------------------------------------------------------------------

    private void SetView(HistoryView view, bool remember)
    {
        var previous = ActiveList;
        _view = view;
        var next = ActiveList;

        if (!ReferenceEquals(previous, next))
        {
            var selected = previous.SelectedItems.Cast<object>().ToList();
            next.SelectedItems.Clear();
            foreach (var item in selected) next.SelectedItems.Add(item);
            if (next.SelectedItem is not null) next.ScrollIntoView(next.SelectedItem);
        }

        ListLayout.Visibility = view == HistoryView.List ? Visibility.Visible : Visibility.Collapsed;
        GridLayout.Visibility = view == HistoryView.Grid ? Visibility.Visible : Visibility.Collapsed;
        (view == HistoryView.Grid ? GridViewButton : ListViewButton).IsChecked = true;
        if (remember) _controller.SaveView(view);
        UpdateViewer();
        QueueThumbnailPass();
    }

    private void View_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || sender is not RadioButton { Tag: string tag } || !Enum.TryParse<HistoryView>(tag, out var view) || view == _view) return;
        SetView(view, remember: true);
        ActiveList.Focus();
    }

    private void GridItem_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        e.Handled = true;
        OpenLarge();
    }

    /// <summary>Grid → list with the clicked image in the large preview (for this session only).</summary>
    private void OpenLarge()
    {
        if (Current is not { } current) return;
        GridList.SelectedItems.Clear();
        GridList.SelectedItem = current;
        SetView(HistoryView.List, remember: false);
    }

    private void List_ScrollChanged(object sender, ScrollChangedEventArgs e) => QueueThumbnailPass();

    /// <summary>Runs after layout settles so container positions are current.</summary>
    private void QueueThumbnailPass()
    {
        if (_thumbnailPassQueued) return;
        _thumbnailPassQueued = true;
        Dispatcher.BeginInvoke(() =>
        {
            _thumbnailPassQueued = false;
            LoadVisibleThumbnails();
        }, DispatcherPriority.Background);
    }

    /// <summary>Decodes thumbnails only for items on (or just beyond) screen.</summary>
    private void LoadVisibleThumbnails()
    {
        var list = ActiveList;
        if (!list.IsVisible) return;
        var margin = list.ActualHeight / 2;
        var viewport = new Rect(0, -margin, list.ActualWidth, list.ActualHeight + margin * 2);
        for (var i = 0; i < _items.Count; i++)
        {
            if (list.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement container || !container.IsVisible) continue;
            var bounds = container.TransformToAncestor(list).TransformBounds(new Rect(container.RenderSize));
            if (bounds.IntersectsWith(viewport)) _items[i].EnsureThumbnail();
        }
    }

    // ---- viewer -----------------------------------------------------------------------

    private void UpdateViewer()
    {
        var count = ActiveList.SelectedItems.Count;
        EditButton.IsEnabled = count == 1;
        ExportButton.IsEnabled = count > 0;
        DeleteButton.IsEnabled = count > 0;

        Preview.Source = null;
        Preview.Visibility = Visibility.Visible;
        Player.Close();
        Player.Visibility = Visibility.Collapsed;
        SelectionInfo.Text = "";
        CopyOverlay.Visibility = Visibility.Collapsed;
        // The grid has no preview; skip decoding the full image there.
        if (_view == HistoryView.Grid) return;
        if (count > 1)
        {
            SelectionInfo.Text = $"{count} 件を選択中";
            return;
        }
        if (Current is not { } current) return;

        if (current.IsVideo)
        {
            ShowVideo(current);
            return;
        }
        try
        {
            Preview.Source = CaptureStore.LoadBitmap(current.Item.FullPath);
            SetCopyOverlay(asFile: false);
        }
        catch (Exception e) when (e is IOException or FormatException or NotSupportedException or UnauthorizedAccessException)
        {
            SelectionInfo.Text = "画像を読み込めませんでした";
            Log.Warn($"preview failed: {current.Item.FullPath}: {e.Message}");
        }
    }

    private void ShowVideo(CaptureListItem item)
    {
        Preview.Visibility = Visibility.Collapsed;
        Player.Visibility = Visibility.Visible;
        Player.Open(item.Item.FullPath);
        SetCopyOverlay(asFile: true);
    }

    /// <summary>A video goes to the clipboard as a file; an image goes as the picture itself.</summary>
    private void SetCopyOverlay(bool asFile)
    {
        CopyOverlay.Visibility = Visibility.Visible;
        // Segoe Fluent Icons: a page for "copy the file", the copy glyph for an image.
        CopyOverlayIcon.Text = asFile ? "" : "";
        CopyOverlayText.Text = asFile ? "ファイルをコピー" : "コピー";
        CopyOverlay.ToolTip = asFile
            ? "ファイルとしてコピー (Ctrl+C)。エクスプローラーやチャットに貼り付けられます"
            : "クリップボードにコピー (Ctrl+C)";
    }

    private void HistoryList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ReferenceEquals(sender, ActiveList)) UpdateViewer();
    }

    private async void Capture_Click(object sender, RoutedEventArgs e) => await _controller.CaptureAsync();

    private void Record_Click(object sender, RoutedEventArgs e) => _controller.Recording.Toggle();

    private void UpdateRecordingState()
    {
        var recording = _controller.Recording.IsRecording;
        RecordText.Text = recording ? "停止 (0:00)" : "録画";
        RecordDot.Fill = recording
            ? (System.Windows.Media.Brush)FindResource("TextBrush")
            : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xDC, 0x26, 0x26));
        RecordDot.Width = recording ? 9 : 10;
        RecordDot.Height = recording ? 9 : 10;
        RecordDot.RadiusX = recording ? 1 : 5;
        RecordDot.RadiusY = recording ? 1 : 5;
        RecordButton.ToolTip = recording
            ? $"録画を停止 ({_controller.Settings.Recording.Hotkey})"
            : RecordTooltip;
    }

    /// <summary>
    /// Also reached when the switch is flipped by automation, so it follows the switch
    /// rather than the click, and puts it back if the buffer refused to start.
    /// </summary>
    private void ReplayToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncingReplay) return;
        var wanted = ReplayButton.IsChecked == true;
        if (wanted != _controller.Replay.IsRunning) _controller.ToggleReplay();
        UpdateReplayState();
    }

    private async void ReplaySave_Click(object sender, RoutedEventArgs e) => await _controller.Replay.SaveAsync();

    /// <summary>
    /// The always-on buffer: the toggle shows how far back it reaches, and the save button
    /// only appears while there is something to save.
    /// </summary>
    public void UpdateReplayState()
    {
        var replay = _controller.Replay;
        var settings = _controller.Settings.Recording.Replay;
        var running = replay.IsRunning;
        _syncingReplay = true;
        ReplayButton.IsChecked = running;
        _syncingReplay = false;
        ReplayText.Text = running ? $"常時録画 {replay.BufferedFor:m\\:ss}" : "常時録画";
        ReplayButton.ToolTip = running
            ? $"常時録画を停止（直近 {settings.Minutes} 分を保持）"
            : $"直近 {settings.Minutes} 分をいつでも保存できるようにする";
        ReplaySaveButton.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        ReplaySaveButton.Content = $"直近{settings.Minutes}分を保存";
        ReplaySaveButton.ToolTip = $"さかのぼって保存 ({settings.SaveHotkey})";
    }

    private void Copy_Click(object sender, RoutedEventArgs e) => CopyCurrent();

    private void CopyCurrent()
    {
        if (ActiveList.SelectedItems.Count != 1 || Current is not { } current) return;
        if (current.IsVideo)
        {
            ShowToast(ClipboardHelper.TrySetFile(current.Item.FullPath)
                ? "ファイルとしてコピーしました"
                : "クリップボードが使用中でした。もう一度お試しください");
            return;
        }
        BitmapSource image;
        try
        {
            image = Preview.Source as BitmapSource ?? CaptureStore.LoadBitmap(current.Item.FullPath);
        }
        catch (Exception e) when (e is IOException or FormatException or NotSupportedException or UnauthorizedAccessException)
        {
            ShowToast("画像を読み込めませんでした");
            Log.Warn($"copy failed: {current.Item.FullPath}: {e.Message}");
            return;
        }
        ShowToast(ClipboardHelper.TrySetImage(image) ? "コピーしました" : "クリップボードが使用中でした。もう一度お試しください");
    }

    private void Edit_Click(object sender, RoutedEventArgs e) => OpenEditor();

    private void OpenEditor()
    {
        if (ActiveList.SelectedItems.Count != 1 || Current is not { } current) return;
        // The editor lives in the list layout's viewer pane.
        if (_view == HistoryView.Grid) OpenLarge();

        if (current.IsVideo)
        {
            Player.Close();
            VideoEditor.Open(current.Item, _controller.Store);
            SetEditing(true, video: true);
            return;
        }
        try
        {
            Editor.Open(current.Item, _controller.Store);
        }
        catch (Exception ex) when (ex is IOException or FormatException or NotSupportedException or UnauthorizedAccessException)
        {
            Log.Error("editor open failed", ex);
            MessageBox.Show(this, $"画像を開けませんでした。\n{ex.Message}", "Kirinuki", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        SetEditing(true);
    }

    private void Editor_Finished(object? sender, bool saved)
    {
        SetEditing(false);
        Reload();
        if (saved) ShowToast("保存してコピーしました");
    }

    private void VideoEditor_Finished(object? sender, CaptureItem? saved)
    {
        SetEditing(false);
        Reload(select: saved);
        if (saved is not null) ShowToast("切り抜いた動画を保存しました");
    }

    private void SetEditing(bool editing, bool video = false)
    {
        Editor.Visibility = editing && !video ? Visibility.Visible : Visibility.Collapsed;
        VideoEditor.Visibility = editing && video ? Visibility.Visible : Visibility.Collapsed;
        HistoryPane.IsEnabled = !editing;
        Toolbar.IsEnabled = !editing;
        Preview.Visibility = editing ? Visibility.Hidden : Visibility.Visible;
        if (editing)
        {
            CopyOverlay.Visibility = Visibility.Collapsed;
            Player.Visibility = Visibility.Collapsed;
            if (video) VideoEditor.Focus();
            else Editor.Focus();
        }
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        var items = SelectedItems;
        if (items.Count == 0) return;
        var dialog = new OpenFolderDialog { Title = $"{items.Count} 件の書き出し先を選択" };
        if (_lastExportFolder is not null) dialog.InitialDirectory = _lastExportFolder;
        if (dialog.ShowDialog(this) != true) return;
        _lastExportFolder = dialog.FolderName;
        try
        {
            var written = _controller.Store.Export(items, dialog.FolderName);
            ShowToast($"{written.Count} 件を書き出しました");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error("export failed", ex);
            MessageBox.Show(this, $"書き出しに失敗しました。\n{ex.Message}", "Kirinuki", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Reveal_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { } current) return;
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{current.Item.FullPath}\"") { UseShellExecute = true });
    }

    private void Delete_Click(object sender, RoutedEventArgs e) => DeleteSelected();

    private void DeleteSelected()
    {
        var items = SelectedItems;
        if (items.Count == 0) return;
        var message = items.Count == 1 ? "この画像をごみ箱に移動しますか？" : $"{items.Count} 件の画像をごみ箱に移動しますか？";
        if (MessageBox.Show(this, message, "Kirinuki", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;

        var list = ActiveList;
        var index = list.SelectedIndex;
        Preview.Source = null;
        foreach (var item in items)
        {
            try
            {
                _controller.Store.Delete(item);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
            {
                Log.Error($"delete failed: {item.FullPath}", ex);
            }
        }
        list.SelectedItems.Clear();
        Reload();
        if (_items.Count > 0) list.SelectedIndex = Math.Clamp(index, 0, _items.Count - 1);
    }

    private void Guide_Click(object sender, RoutedEventArgs e) => _controller.ShowGuide();

    private void Settings_Click(object sender, RoutedEventArgs e) => _controller.ShowSettings();

    private void Folder_Click(object sender, RoutedEventArgs e) => _controller.OpenWorkFolder();

    // Drag the preview out as a file, e.g. into a browser upload box or chat window.
    private void Preview_MouseDown(object sender, MouseButtonEventArgs e) => _dragStart = e.GetPosition(this);

    private void Preview_MouseMove(object sender, MouseEventArgs e)
    {
        if (_dragStart is not { } start || e.LeftButton != MouseButtonState.Pressed || Current is not { } current) return;
        var delta = e.GetPosition(this) - start;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _dragStart = null;
        var data = new DataObject(DataFormats.FileDrop, new[] { current.Item.FullPath });
        DragDrop.DoDragDrop(Preview, data, DragDropEffects.Copy);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (Editor.IsOpen || VideoEditor.IsOpen || e.Handled) return;
        var ctrl = Keyboard.Modifiers == ModifierKeys.Control;
        switch (e.Key)
        {
            case Key.C when ctrl:
                CopyCurrent();
                e.Handled = true;
                break;
            case Key.E when ctrl:
                OpenEditor();
                e.Handled = true;
                break;
            case Key.Delete:
                DeleteSelected();
                e.Handled = true;
                break;
            case Key.Enter when _view == HistoryView.Grid && ActiveList.SelectedItems.Count == 1:
                OpenLarge();
                e.Handled = true;
                break;
        }
    }

    private void ShowToast(string message)
    {
        ToastText.Text = message;
        var fade = new DoubleAnimationUsingKeyFrames();
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(120))));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1600))));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(2000))));
        Toast.BeginAnimation(OpacityProperty, fade);
    }

    /// <summary>
    /// Minimizing hides to the tray (taskbar button included). The window state goes back to
    /// normal right away so the next show is the size it had before.
    /// </summary>
    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        if (WindowState != WindowState.Minimized) return;
        WindowState = WindowState.Normal;
        Hide();
    }

    /// <summary>Closing just hides to the tray; quitting is in the tray menu.</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        e.Cancel = true;
        if (Editor.IsOpen && !Editor.TryClose()) return;
        if (VideoEditor.IsOpen) VideoEditor.TryClose();
        Hide();
    }
}
