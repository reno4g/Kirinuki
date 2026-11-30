using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using IOPath = System.IO.Path;
using System.Windows.Threading;
using Kirinuki.Core.Library;
using Kirinuki.Core.Recording;
using Kirinuki.Recording;
using Kirinuki.Shell;

namespace Kirinuki.Views;

/// <summary>
/// Trimming, muting and mosaic for a recording. The result is saved as a new file; the
/// original is never touched, because a hidden copy of a multi-gigabyte video would be a
/// surprise. A mosaic covers the same place for the whole clip.
/// </summary>
internal partial class VideoEditView : UserControl
{
    private const string PlayGlyph = "";
    private const string PauseGlyph = "";
    private const double HandleWidth = 10;

    /// <summary>Smaller drags are a mis-click rather than an area.</summary>
    private const double MinimumDragPixels = 8;

    private readonly DispatcherTimer _tick;
    private readonly List<FrameArea> _areas = [];
    private FrameArea? _crop;
    private CaptureItem? _item;
    private CaptureStore? _store;
    private TimeSpan _duration;
    private TimeSpan _start;
    private TimeSpan _end;
    private long _sourceBytes;
    private int _videoWidth;
    private int _videoHeight;
    private bool _playing;
    private DragTarget _dragging;
    private Point? _drawStart;
    private Rectangle? _drawing;
    private CancellationTokenSource? _export;

    private enum DragTarget { None, Start, End, PlayHead }

    public VideoEditView()
    {
        InitializeComponent();
        _tick = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(100) };
        _tick.Tick += (_, _) => OnPlaybackTick();
    }

    /// <summary>true when a trimmed copy was written.</summary>
    public event EventHandler<CaptureItem?>? Finished;

    public bool IsOpen => _item is not null;

    public void Open(CaptureItem item, CaptureStore store)
    {
        _item = item;
        _store = store;
        _sourceBytes = new FileInfo(item.FullPath).Length;
        var info = Mp4Probe.TryRead(item.FullPath);
        _duration = info?.Duration ?? TimeSpan.Zero;
        _videoWidth = info?.Width ?? 0;
        _videoHeight = info?.Height ?? 0;
        _start = TimeSpan.Zero;
        _end = _duration;
        AudioToggle.IsChecked = true;
        UpdateAudioLabel();
        _areas.Clear();
        _crop = null;
        MosaicToggle.IsChecked = false;
        CropToggle.IsChecked = false;
        SetMosaicMode(false);

        Media.Source = new Uri(item.FullPath);
        Media.Play();
        Media.Pause();
        SetPlaying(false);
        UpdateRange();
        Focus();
    }

    public bool TryClose()
    {
        if (!IsOpen) return true;
        // While a mosaic is being written out, the same gesture stops that instead.
        if (_export is { } export)
        {
            export.Cancel();
            return false;
        }
        Close(null);
        return true;
    }

    private void Close(CaptureItem? saved)
    {
        _export?.Cancel();
        _tick.Stop();
        Media.Stop();
        Media.Close();
        Media.Source = null;
        _item = null;
        _store = null;
        _playing = false;
        Finished?.Invoke(this, saved);
    }

    // ---- playback ---------------------------------------------------------------------

    private void Media_Opened(object sender, RoutedEventArgs e)
    {
        if (_duration <= TimeSpan.Zero && Media.NaturalDuration.HasTimeSpan)
        {
            _duration = Media.NaturalDuration.TimeSpan;
            _end = _duration;
        }
        UpdateRange();
    }

    private void Media_Ended(object sender, RoutedEventArgs e)
    {
        Media.Pause();
        Media.Position = _start;
        SetPlaying(false);
        UpdatePlayHead();
    }

    private void Media_Failed(object sender, ExceptionRoutedEventArgs e)
    {
        Log.Error("video edit playback failed", e.ErrorException);
        HintText.Text = "この動画は再生できませんでしたが、切り抜きは試せます。";
        BigPlayButton.Visibility = Visibility.Collapsed;
    }

    private void PlayPause_Click(object sender, RoutedEventArgs e) => TogglePlay();

    private void TogglePlay()
    {
        if (!IsOpen) return;
        if (_playing)
        {
            Media.Pause();
        }
        else
        {
            // Playing always previews the kept range.
            if (Media.Position < _start || Media.Position >= _end) Media.Position = _start;
            Media.Play();
        }
        SetPlaying(!_playing);
    }

    private void SetPlaying(bool playing)
    {
        _playing = playing;
        PlayButton.Content = playing ? PauseGlyph : PlayGlyph;
        BigPlayButton.Visibility = playing || MosaicMode ? Visibility.Collapsed : Visibility.Visible;
        if (playing) _tick.Start();
        else _tick.Stop();
    }

    private void OnPlaybackTick()
    {
        if (Media.Position >= _end)
        {
            Media.Pause();
            Media.Position = _start;
            SetPlaying(false);
        }
        UpdatePlayHead();
    }

    // ---- range ------------------------------------------------------------------------

    private double TrackWidth => Math.Max(1, RangeArea.ActualWidth - HandleWidth);

    private double ToX(TimeSpan time) =>
        _duration <= TimeSpan.Zero ? 0 : time.TotalSeconds / _duration.TotalSeconds * TrackWidth;

    private TimeSpan ToTime(double x) =>
        _duration <= TimeSpan.Zero ? TimeSpan.Zero
            : TimeSpan.FromSeconds(Math.Clamp(x / TrackWidth, 0, 1) * _duration.TotalSeconds);

    private void RangeArea_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateRange();

    private void RangeArea_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!IsOpen) return;
        var x = e.GetPosition(RangeArea).X;
        var startDistance = Math.Abs(x - (ToX(_start) + HandleWidth / 2));
        var endDistance = Math.Abs(x - (ToX(_end) + HandleWidth / 2));
        _dragging = Math.Min(startDistance, endDistance) <= 14
            ? (startDistance <= endDistance ? DragTarget.Start : DragTarget.End)
            : DragTarget.PlayHead;
        RangeArea.CaptureMouse();
        MoveDragged(x);
    }

    private void RangeArea_MouseMove(object sender, MouseEventArgs e)
    {
        if (_dragging == DragTarget.None) return;
        MoveDragged(e.GetPosition(RangeArea).X);
    }

    private void RangeArea_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragging == DragTarget.None) return;
        _dragging = DragTarget.None;
        RangeArea.ReleaseMouseCapture();
    }

    private void MoveDragged(double x)
    {
        var time = ToTime(x - HandleWidth / 2);
        switch (_dragging)
        {
            case DragTarget.Start:
                _start = TimeSpan.FromSeconds(Math.Min(time.TotalSeconds, _end.TotalSeconds - 0.5));
                if (_start < TimeSpan.Zero) _start = TimeSpan.Zero;
                Media.Position = _start;
                break;
            case DragTarget.End:
                _end = TimeSpan.FromSeconds(Math.Max(time.TotalSeconds, _start.TotalSeconds + 0.5));
                if (_end > _duration) _end = _duration;
                Media.Position = _end;
                break;
            case DragTarget.PlayHead:
                Media.Position = time;
                break;
        }
        UpdateRange();
    }

    private void SetStart_Click(object sender, RoutedEventArgs e)
    {
        _start = TimeSpan.FromSeconds(Math.Min(Media.Position.TotalSeconds, _end.TotalSeconds - 0.5));
        if (_start < TimeSpan.Zero) _start = TimeSpan.Zero;
        UpdateRange();
    }

    private void SetEnd_Click(object sender, RoutedEventArgs e)
    {
        _end = TimeSpan.FromSeconds(Math.Max(Media.Position.TotalSeconds, _start.TotalSeconds + 0.5));
        if (_end > _duration) _end = _duration;
        UpdateRange();
    }

    private void ResetRange_Click(object sender, RoutedEventArgs e)
    {
        _start = TimeSpan.Zero;
        _end = _duration;
        UpdateRange();
    }

    private void UpdateRange()
    {
        var startX = ToX(_start);
        var endX = ToX(_end);
        StartHandle.Margin = new Thickness(startX, 0, 0, 0);
        EndHandle.Margin = new Thickness(endX, 0, 0, 0);
        KeptRange.Margin = new Thickness(startX + HandleWidth / 2, 0, 0, 0);
        KeptRange.Width = Math.Max(0, endX - startX);

        var kept = _end - _start;
        // Cutting without re-encoding starts at the key frame at or before the handle, so
        // the real start can be up to a second earlier. Say so rather than surprise them.
        // A mosaic re-encodes every frame anyway, and then the start is exact.
        var note = Rewrites
            ? "作り直すので開始位置はそのまま・書き出しに時間がかかります"
            : "開始は最大1秒手前になります";
        RangeText.Text = $"{Format(_start)} 〜 {Format(_end)}（{Format(kept)}）・ {note}";
        // A smaller picture needs proportionally fewer bits, so the estimate follows it.
        var pictureShare = _crop is { } crop && _videoWidth > 0 && _videoHeight > 0
            ? (double)crop.Width * crop.Height / (_videoWidth * (double)_videoHeight)
            : 1;
        SizeText.Text = _duration > TimeSpan.Zero
            ? $"おおよそ {Math.Max(1, (long)(_sourceBytes * (kept.TotalSeconds / _duration.TotalSeconds) * pictureShare / 1024 / 1024))} MB"
              + (_crop is { } size ? $"・{size.Width} × {size.Height}" : "")
            : "";
        SaveButton.IsEnabled = kept > TimeSpan.FromSeconds(0.4);
        UpdatePlayHead();
    }

    private void UpdatePlayHead() =>
        PlayHead.Margin = new Thickness(ToX(Media.Position) + HandleWidth / 2, 0, 0, 0);

    private static string Format(TimeSpan time) => $"{(int)time.TotalMinutes}:{time.Seconds:00}";

    private void Audio_Changed(object sender, RoutedEventArgs e) => UpdateAudioLabel();

    private void UpdateAudioLabel()
    {
        // The switch starts out checked, which fires before the rest of the view exists.
        if (AudioLabel is null) return;
        var keep = AudioToggle.IsChecked == true;
        AudioLabel.Text = keep ? "音あり" : "音なし";
        AudioIcon.Text = keep ? "" : "";
    }

    // ---- mosaic and picture crop ------------------------------------------------------

    private bool MosaicMode => MosaicToggle.IsChecked == true;

    private bool CropMode => CropToggle.IsChecked == true;

    private bool HasMosaic => _areas.Count > 0;

    private bool HasCrop => _crop is not null;

    /// <summary>Whether saving has to rebuild the picture rather than copy it across.</summary>
    private bool Rewrites => HasMosaic || HasCrop;

    /// <summary>Follows the switch itself, so automation and the keyboard behave like a click.</summary>
    private void MosaicMode_Changed(object sender, RoutedEventArgs e) => SetMosaicMode(MosaicMode);

    private void CropMode_Changed(object sender, RoutedEventArgs e) => SetCropMode(CropMode);

    private void SetMosaicMode(bool on)
    {
        if (MosaicLayer is null) return;
        MosaicToggle.IsChecked = on;
        if (on) CropToggle.IsChecked = false;
        UpdateDrawingMode();
    }

    private void SetCropMode(bool on)
    {
        if (MosaicLayer is null) return;
        CropToggle.IsChecked = on;
        if (on) MosaicToggle.IsChecked = false;
        UpdateDrawingMode();
    }

    /// <summary>One layer serves both tools, so what a drag does is decided here.</summary>
    private void UpdateDrawingMode()
    {
        var drawing = MosaicMode || CropMode;
        MosaicLayer.IsHitTestVisible = drawing;
        // The big play button sits in the middle of the picture and would swallow drags.
        BigPlayButton.Visibility = drawing || _playing ? Visibility.Collapsed : Visibility.Visible;
        MosaicLabel.Text = MosaicMode ? "描いて指定" : "モザイク";
        CropLabel.Text = CropMode ? "残す範囲をドラッグ" : "画面の切り抜き";
        UpdateMosaicState();
    }

    private void ClearMosaic_Click(object sender, RoutedEventArgs e)
    {
        _areas.Clear();
        UpdateMosaicState();
    }

    private void ClearCrop_Click(object sender, RoutedEventArgs e)
    {
        _crop = null;
        UpdateMosaicState();
    }

    private void UpdateMosaicState()
    {
        ClearMosaicButton.Visibility = HasMosaic ? Visibility.Visible : Visibility.Collapsed;
        ClearMosaicButton.Content = _areas.Count > 1 ? $"モザイクを消す（{_areas.Count}）" : "モザイクを消す";
        ClearCropButton.Visibility = HasCrop ? Visibility.Visible : Visibility.Collapsed;
        SaveButton.Content = Rewrites ? "加工して保存" : "切り抜いて保存";
        RedrawAreas();
        UpdateRange();
    }

    /// <summary>Where the picture actually sits inside the player, letterboxing included.</summary>
    private Rect PictureRect()
    {
        var width = MosaicLayer.ActualWidth;
        var height = MosaicLayer.ActualHeight;
        if (_videoWidth <= 0 || _videoHeight <= 0 || width <= 0 || height <= 0) return Rect.Empty;
        var scale = Math.Min(width / _videoWidth, height / _videoHeight);
        var shown = new Size(_videoWidth * scale, _videoHeight * scale);
        return new Rect(new Point((width - shown.Width) / 2, (height - shown.Height) / 2), shown);
    }

    private FrameArea? ToVideo(Rect rect)
    {
        var picture = PictureRect();
        if (picture.IsEmpty || picture.Width <= 0) return null;
        var scale = _videoWidth / picture.Width;
        var area = new FrameArea(
            (int)Math.Round((rect.X - picture.X) * scale),
            (int)Math.Round((rect.Y - picture.Y) * scale),
            (int)Math.Round(rect.Width * scale),
            (int)Math.Round(rect.Height * scale)).Clamp(_videoWidth, _videoHeight);
        return area.IsEmpty ? null : area;
    }

    private Rect ToDisplay(FrameArea area)
    {
        var picture = PictureRect();
        if (picture.IsEmpty) return Rect.Empty;
        var scale = picture.Width / _videoWidth;
        return new Rect(picture.X + area.X * scale, picture.Y + area.Y * scale, area.Width * scale, area.Height * scale);
    }

    private void MosaicLayer_SizeChanged(object sender, SizeChangedEventArgs e) => RedrawAreas();

    private void MosaicLayer_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!IsOpen || (!MosaicMode && !CropMode)) return;
        var point = e.GetPosition(MosaicLayer);
        if (!PictureRect().Contains(point)) return;
        _drawStart = point;
        _drawing = NewRectangle(dashed: true);
        MosaicLayer.Children.Add(_drawing);
        MosaicLayer.CaptureMouse();
    }

    private void MosaicLayer_MouseMove(object sender, MouseEventArgs e)
    {
        if (_drawStart is not { } origin || _drawing is null) return;
        Place(_drawing, Rect.Intersect(new Rect(origin, e.GetPosition(MosaicLayer)), PictureRect()));
    }

    private void MosaicLayer_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_drawStart is not { } origin) return;
        MosaicLayer.ReleaseMouseCapture();
        var drawn = Rect.Intersect(new Rect(origin, e.GetPosition(MosaicLayer)), PictureRect());
        _drawStart = null;
        _drawing = null;

        if (drawn.Width >= MinimumDragPixels && drawn.Height >= MinimumDragPixels && ToVideo(drawn) is { } area)
        {
            if (CropMode) _crop = area;
            else _areas.Add(area);
        }
        UpdateMosaicState();
    }

    private void RedrawAreas()
    {
        MosaicLayer.Children.Clear();
        _drawing = null;
        if (_videoWidth <= 0) return;
        if (_crop is { } crop) DrawCrop(crop);
        foreach (var area in _areas)
        {
            var box = NewRectangle(dashed: false);
            Place(box, ToDisplay(area));
            MosaicLayer.Children.Add(box);
            MosaicLayer.Children.Add(RemoveBadge(area));
        }
    }

    /// <summary>Dims everything that is about to be cut away and labels the size that is left.</summary>
    private void DrawCrop(FrameArea crop)
    {
        var picture = PictureRect();
        var kept = ToDisplay(crop);
        if (picture.IsEmpty || kept.IsEmpty) return;

        var outside = new GeometryGroup { FillRule = FillRule.EvenOdd };
        outside.Children.Add(new RectangleGeometry(picture));
        outside.Children.Add(new RectangleGeometry(kept));
        MosaicLayer.Children.Add(new System.Windows.Shapes.Path
        {
            Data = outside,
            Fill = new SolidColorBrush(Color.FromArgb(150, 0, 0, 0)),
            IsHitTestVisible = false,
        });

        var frame = new Rectangle
        {
            Width = Math.Max(0, kept.Width),
            Height = Math.Max(0, kept.Height),
            Stroke = Brushes.White,
            StrokeThickness = 1.5,
            StrokeDashArray = [4, 3],
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(frame, kept.X);
        Canvas.SetTop(frame, kept.Y);
        MosaicLayer.Children.Add(frame);

        var label = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(200, 0, 0, 0)),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 2, 6, 2),
            IsHitTestVisible = false,
            Child = new TextBlock
            {
                Text = $"{crop.Width} × {crop.Height}",
                Foreground = Brushes.White,
                FontSize = 11,
            },
        };
        Canvas.SetLeft(label, kept.X + 4);
        Canvas.SetTop(label, Math.Max(picture.Y, kept.Y - 22));
        MosaicLayer.Children.Add(label);
    }

    private static Rectangle NewRectangle(bool dashed) => new()
    {
        Fill = new SolidColorBrush(Color.FromArgb(dashed ? (byte)60 : (byte)150, 0, 0, 0)),
        Stroke = Brushes.White,
        StrokeThickness = 1.5,
        StrokeDashArray = dashed ? [4, 3] : null,
        IsHitTestVisible = false,
    };

    /// <summary>A small x in the corner of each area, so one can be taken back on its own.</summary>
    private Button RemoveBadge(FrameArea area)
    {
        var rect = ToDisplay(area);
        var button = new Button
        {
            Content = "✕",
            Width = 22,
            Height = 22,
            Padding = new Thickness(0),
            Margin = new Thickness(0),
            FontSize = 11,
            Cursor = Cursors.Hand,
            ToolTip = "このモザイクを消す",
        };
        button.Click += (_, _) =>
        {
            _areas.Remove(area);
            UpdateMosaicState();
        };
        Canvas.SetLeft(button, Math.Max(rect.X, rect.Right - 24));
        Canvas.SetTop(button, rect.Y + 2);
        return button;
    }

    private static void Place(Rectangle shape, Rect rect)
    {
        shape.Width = Math.Max(0, rect.Width);
        shape.Height = Math.Max(0, rect.Height);
        Canvas.SetLeft(shape, rect.X);
        Canvas.SetTop(shape, rect.Y);
    }

    // ---- saving -----------------------------------------------------------------------

    private async void Save_Click(object sender, RoutedEventArgs e) => await SaveAsync();

    private async Task SaveAsync()
    {
        if (_item is not { } item || _store is not { } store || _export is not null) return;
        var keepAudio = AudioToggle.IsChecked == true;
        var request = new RewriteRequest(_areas.ToList(), _crop, _start, _end, keepAudio);
        var start = _start;
        var end = _end;

        Media.Pause();
        SetPlaying(false);
        SaveButton.IsEnabled = false;
        SaveButton.Content = "書き出し中…";
        // The player holds the source file open; the writer needs it readable.
        Media.Close();

        var destination = store.TrimmedVideoPath(item);
        using var export = new CancellationTokenSource();
        _export = export;
        try
        {
            TrimResult result;
            if (request.ChangesPixels)
            {
                // Changing the picture means re-encoding, so it takes a while and can be
                // stopped. The upside is that the clip starts exactly where it was asked.
                ShowProgress(0);
                var progress = new Progress<double>(ShowProgress);
                result = await Task.Run(() => Mp4Rewriter.Apply(item.FullPath, destination, request, progress, export.Token),
                    export.Token);
                Log.Info($"rewrote {item.FileName} -> {IOPath.GetFileName(result.Path)} " +
                         $"({request.Mosaics.Count} mosaics, crop={request.Crop?.ToString() ?? "none"}, " +
                         $"{result.Duration.TotalSeconds:0.0}s audio={keepAudio})");
            }
            else
            {
                result = await Task.Run(() => Mp4Trimmer.Trim(item.FullPath, destination, start, end, keepAudio));
                Log.Info($"trimmed {item.FileName} -> {IOPath.GetFileName(result.Path)} " +
                         $"({result.ActualStart.TotalSeconds:0.0}s +{result.Duration.TotalSeconds:0.0}s audio={keepAudio})");
            }
            _export = null;
            Close(new CaptureItem(result.Path, File.GetCreationTime(result.Path)));
        }
        catch (OperationCanceledException)
        {
            Log.Info("video export cancelled");
            TryDelete(destination);
            ResumeAfterFailedSave(item);
        }
        catch (Exception ex)
        {
            Log.Error("video export failed", ex);
            TryDelete(destination);
            MessageBox.Show(Window.GetWindow(this), $"書き出しに失敗しました。\n{ex.Message}", "Kirinuki",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            ResumeAfterFailedSave(item);
        }
        finally
        {
            _export = null;
            ProgressPanel.Visibility = Visibility.Collapsed;
        }
    }

    private void ResumeAfterFailedSave(CaptureItem item)
    {
        SaveButton.Content = Rewrites ? "加工して保存" : "切り抜いて保存";
        SaveButton.IsEnabled = true;
        Media.Source = new Uri(item.FullPath);
    }

    private void ShowProgress(double done)
    {
        ProgressPanel.Visibility = Visibility.Visible;
        ProgressBarControl.Value = Math.Clamp(done * 100, 0, 100);
        ProgressText.Text = $"作り直して書き出し中… {done * 100:0}%";
    }

    private void CancelExport_Click(object sender, RoutedEventArgs e) => _export?.Cancel();

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => TryClose();

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (!IsOpen || e.Handled) return;
        var ctrl = Keyboard.Modifiers == ModifierKeys.Control;
        e.Handled = true;
        switch (e.Key)
        {
            case Key.Space: TogglePlay(); break;
            case Key.OemOpenBrackets: SetStart_Click(this, e); break;
            case Key.OemCloseBrackets: SetEnd_Click(this, e); break;
            case Key.M when Keyboard.Modifiers == ModifierKeys.None: SetMosaicMode(!MosaicMode); break;
            case Key.C when Keyboard.Modifiers == ModifierKeys.None: SetCropMode(!CropMode); break;
            case Key.S when ctrl: _ = SaveAsync(); break;
            case Key.Escape: TryClose(); break;
            default: e.Handled = false; break;
        }
    }
}
