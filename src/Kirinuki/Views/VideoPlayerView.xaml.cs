using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Kirinuki.Shell;

namespace Kirinuki.Views;

internal partial class VideoPlayerView : UserControl
{
    private const string PlayGlyph = "";
    private const string PauseGlyph = "";

    private readonly DispatcherTimer _tick;
    private bool _playing;
    private bool _scrubbing;
    private bool _updatingSlider;

    public VideoPlayerView()
    {
        InitializeComponent();
        _tick = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(100) };
        _tick.Tick += (_, _) => UpdatePosition();
        Media.Volume = VolumeSlider.Value;
    }

    public bool IsOpen { get; private set; }

    public void Open(string path)
    {
        Close();
        IsOpen = true;
        ErrorText.Visibility = Visibility.Collapsed;
        Media.Source = new Uri(path);
        // Pulls in the first frame so the player does not sit on a black rectangle.
        Media.Play();
        Media.Pause();
        SetPlaying(false);
    }

    /// <summary>Stops playback and releases the file so it can be deleted or overwritten.</summary>
    public void Close()
    {
        _tick.Stop();
        if (Media.Source is null)
        {
            IsOpen = false;
            return;
        }
        Media.Stop();
        Media.Close();
        Media.Source = null;
        IsOpen = false;
        _playing = false;
        PositionSlider.Value = 0;
        TimeText.Text = "0:00 / 0:00";
    }

    public void TogglePlay()
    {
        if (!IsOpen) return;
        if (_playing) Media.Pause();
        else Media.Play();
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

    private void PlayPause_Click(object sender, RoutedEventArgs e) => TogglePlay();

    private void Media_Opened(object sender, RoutedEventArgs e)
    {
        PositionSlider.Maximum = Media.NaturalDuration.HasTimeSpan ? Media.NaturalDuration.TimeSpan.TotalSeconds : 0;
        UpdatePosition();
    }

    private void Media_Ended(object sender, RoutedEventArgs e)
    {
        Media.Pause();
        Media.Position = TimeSpan.Zero;
        SetPlaying(false);
        UpdatePosition();
    }

    private void Media_Failed(object sender, ExceptionRoutedEventArgs e)
    {
        Log.Error("video playback failed", e.ErrorException);
        ErrorText.Text = "この動画は再生できませんでした。\nファイルは作業フォルダにあります。";
        ErrorText.Visibility = Visibility.Visible;
        BigPlayButton.Visibility = Visibility.Collapsed;
        SetPlaying(false);
    }

    private void UpdatePosition()
    {
        if (_scrubbing) return;
        var total = Media.NaturalDuration.HasTimeSpan ? Media.NaturalDuration.TimeSpan : TimeSpan.Zero;
        _updatingSlider = true;
        PositionSlider.Value = Media.Position.TotalSeconds;
        _updatingSlider = false;
        TimeText.Text = $"{Format(Media.Position)} / {Format(total)}";
    }

    private static string Format(TimeSpan time) => $"{(int)time.TotalMinutes}:{time.Seconds:00}";

    private void Position_DragStarted(object sender, System.Windows.Input.MouseButtonEventArgs e) => _scrubbing = true;

    private void Position_DragCompleted(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        _scrubbing = false;
        Media.Position = TimeSpan.FromSeconds(PositionSlider.Value);
        UpdatePosition();
    }

    private void Position_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updatingSlider || !IsOpen) return;
        Media.Position = TimeSpan.FromSeconds(e.NewValue);
        if (_scrubbing)
        {
            var total = Media.NaturalDuration.HasTimeSpan ? Media.NaturalDuration.TimeSpan : TimeSpan.Zero;
            TimeText.Text = $"{Format(Media.Position)} / {Format(total)}";
        }
    }

    private void Volume_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) => Media.Volume = e.NewValue;
}
