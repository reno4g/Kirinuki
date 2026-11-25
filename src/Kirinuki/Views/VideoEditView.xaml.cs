using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Kirinuki.Core.Library;
using Kirinuki.Recording;
using Kirinuki.Shell;

namespace Kirinuki.Views;

/// <summary>
/// Trimming and muting for a recording. The result is saved as a new file; the original is
/// never touched, because a hidden copy of a multi-gigabyte video would be a surprise.
/// </summary>
internal partial class VideoEditView : UserControl
{
    private const string PlayGlyph = "";
    private const string PauseGlyph = "";
    private const double HandleWidth = 10;

    private readonly DispatcherTimer _tick;
    private CaptureItem? _item;
    private CaptureStore? _store;
    private TimeSpan _duration;
    private TimeSpan _start;
    private TimeSpan _end;
    private long _sourceBytes;
    private bool _playing;
    private DragTarget _dragging;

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
        _duration = Mp4Probe.TryRead(item.FullPath)?.Duration ?? TimeSpan.Zero;
        _start = TimeSpan.Zero;
        _end = _duration;
        AudioToggle.IsChecked = true;
        UpdateAudioLabel();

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
        Close(null);
        return true;
    }

    private void Close(CaptureItem? saved)
    {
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
        BigPlayButton.Visibility = playing ? Visibility.Collapsed : Visibility.Visible;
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
        RangeText.Text = $"{Format(_start)} 〜 {Format(_end)}（{Format(kept)}）・ 開始は最大1秒手前になります";
        SizeText.Text = _duration > TimeSpan.Zero
            ? $"おおよそ {Math.Max(1, (long)(_sourceBytes * (kept.TotalSeconds / _duration.TotalSeconds) / 1024 / 1024))} MB"
            : "";
        SaveButton.IsEnabled = kept > TimeSpan.FromSeconds(0.4);
        UpdatePlayHead();
    }

    private void UpdatePlayHead() =>
        PlayHead.Margin = new Thickness(ToX(Media.Position) + HandleWidth / 2, 0, 0, 0);

    private static string Format(TimeSpan time) => $"{(int)time.TotalMinutes}:{time.Seconds:00}";

    private void Audio_Click(object sender, RoutedEventArgs e) => UpdateAudioLabel();

    private void UpdateAudioLabel()
    {
        var keep = AudioToggle.IsChecked == true;
        AudioLabel.Text = keep ? "音あり" : "音なし";
        AudioIcon.Text = keep ? "" : "";
    }

    // ---- saving -----------------------------------------------------------------------

    private async void Save_Click(object sender, RoutedEventArgs e) => await SaveAsync();

    private async Task SaveAsync()
    {
        if (_item is not { } item || _store is not { } store) return;
        var keepAudio = AudioToggle.IsChecked == true;
        var start = _start;
        var end = _end;

        Media.Pause();
        SetPlaying(false);
        SaveButton.IsEnabled = false;
        SaveButton.Content = "書き出し中…";
        // The player holds the source file open; the trimmer needs it readable.
        Media.Close();

        try
        {
            var destination = store.TrimmedVideoPath(item);
            var result = await Task.Run(() => Mp4Trimmer.Trim(item.FullPath, destination, start, end, keepAudio));
            Log.Info($"trimmed {item.FileName} -> {Path.GetFileName(result.Path)} " +
                     $"({result.ActualStart.TotalSeconds:0.0}s +{result.Duration.TotalSeconds:0.0}s audio={keepAudio})");
            Close(new CaptureItem(result.Path, File.GetCreationTime(result.Path)));
        }
        catch (Exception ex)
        {
            Log.Error("trim failed", ex);
            MessageBox.Show(Window.GetWindow(this), $"切り抜きに失敗しました。\n{ex.Message}", "Kirinuki",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            SaveButton.Content = "切り抜いて保存";
            SaveButton.IsEnabled = true;
            Media.Source = new Uri(item.FullPath);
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
            case Key.S when ctrl: _ = SaveAsync(); break;
            case Key.Escape: TryClose(); break;
            default: e.Handled = false; break;
        }
    }
}
