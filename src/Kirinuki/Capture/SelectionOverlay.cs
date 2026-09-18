using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Path = System.Windows.Shapes.Path;
using Rectangle = System.Windows.Shapes.Rectangle;
using Kirinuki.Shell;

namespace Kirinuki.Capture;

/// <summary>
/// Fullscreen window over one monitor showing a frozen screenshot of it, dimmed except
/// for the region being dragged.
/// </summary>
internal sealed class SelectionOverlay : Window
{
    private const double MinSelection = 4;

    private readonly System.Drawing.Rectangle _bounds;
    private readonly BitmapSource _shot;
    private readonly RectangleGeometry _hole = new();
    private readonly Rectangle _frame;
    private readonly Border _label;
    private readonly TextBlock _labelText;
    private Point? _start;

    public SelectionOverlay(System.Drawing.Rectangle bounds, BitmapSource shot)
    {
        _bounds = bounds;
        _shot = shot;

        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Width = 200; Height = 200;
        Cursor = Cursors.Cross;
        Background = Brushes.Black;
        Title = "Kirinuki - 範囲選択";

        var dim = new Path
        {
            Fill = new SolidColorBrush(Color.FromArgb(0x70, 0, 0, 0)),
            Data = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(0, 0, 100000, 100000)), _hole),
        };
        _frame = new Rectangle
        {
            Stroke = Brushes.White,
            StrokeThickness = 1,
            StrokeDashArray = [4, 3],
            Visibility = Visibility.Collapsed,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
        };
        _labelText = new TextBlock { Foreground = Brushes.White, FontSize = 12, FontFamily = new FontFamily("Segoe UI") };
        _label = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xCC, 0x11, 0x18, 0x27)),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 2, 6, 2),
            Child = _labelText,
            Visibility = Visibility.Collapsed,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
        };
        var hint = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xCC, 0x11, 0x18, 0x27)),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12, 6, 12, 6),
            Margin = new Thickness(0, 24, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
            Child = new TextBlock
            {
                Text = "ドラッグして範囲を選択　・　Esc / 右クリックでキャンセル",
                Foreground = Brushes.White,
                FontSize = 13,
            },
        };

        var root = new Grid();
        root.Children.Add(new Image { Source = shot, Stretch = Stretch.Fill });
        root.Children.Add(dim);
        root.Children.Add(_frame);
        root.Children.Add(_label);
        root.Children.Add(hint);
        Content = root;

        SourceInitialized += (_, _) => PlaceOnMonitor();
    }

    /// <summary>Raised with the selected region cropped from the screenshot, or null when cancelled.</summary>
    public event EventHandler<BitmapSource?>? Finished;

    public bool ContainsScreenPoint(int x, int y) => _bounds.Contains(x, y);

    /// <summary>
    /// Moves the window onto its monitor in physical pixels, then maximizes: WPF then sizes
    /// its layout for that monitor's DPI itself (a borderless maximized window covers the taskbar too).
    /// </summary>
    private void PlaceOnMonitor()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, _bounds.X + 10, _bounds.Y + 10, 200, 200, Native.SWP_NOACTIVATE);
        WindowState = WindowState.Maximized;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Finished?.Invoke(this, null);
        }
        base.OnKeyDown(e);
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        e.Handled = true;
        Finished?.Invoke(this, null);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        _start = e.GetPosition(this);
        CaptureMouse();
        UpdateSelection(_start.Value);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_start is not null) UpdateSelection(e.GetPosition(this));
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (_start is null) return;
        ReleaseMouseCapture();
        var selection = new Rect(_start.Value, e.GetPosition(this));
        _start = null;
        if (selection.Width < MinSelection || selection.Height < MinSelection)
        {
            ClearSelection();
            return;
        }
        Finished?.Invoke(this, Crop(selection));
    }

    private void UpdateSelection(Point current)
    {
        var rect = new Rect(_start!.Value, current);
        _hole.Rect = rect;
        _frame.Visibility = Visibility.Visible;
        _frame.Margin = new Thickness(rect.X - 0.5, rect.Y - 0.5, 0, 0);
        _frame.Width = rect.Width + 1;
        _frame.Height = rect.Height + 1;

        var pixels = ToPixels(rect);
        _labelText.Text = $"{pixels.Width} × {pixels.Height}";
        _label.Visibility = Visibility.Visible;
        var labelY = rect.Bottom + 6 + 24 > ActualHeight ? rect.Top - 26 : rect.Bottom + 6;
        _label.Margin = new Thickness(rect.Left, Math.Max(0, labelY), 0, 0);
    }

    private void ClearSelection()
    {
        _hole.Rect = Rect.Empty;
        _frame.Visibility = Visibility.Collapsed;
        _label.Visibility = Visibility.Collapsed;
    }

    /// <summary>The screenshot is stretched over the window, so window→pixel is a plain ratio.</summary>
    private Int32Rect ToPixels(Rect rect)
    {
        var sx = _shot.PixelWidth / Math.Max(1, ActualWidth);
        var sy = _shot.PixelHeight / Math.Max(1, ActualHeight);
        var x1 = (int)Math.Clamp(Math.Round(rect.Left * sx), 0, _shot.PixelWidth);
        var y1 = (int)Math.Clamp(Math.Round(rect.Top * sy), 0, _shot.PixelHeight);
        var x2 = (int)Math.Clamp(Math.Round(rect.Right * sx), 0, _shot.PixelWidth);
        var y2 = (int)Math.Clamp(Math.Round(rect.Bottom * sy), 0, _shot.PixelHeight);
        return new Int32Rect(x1, y1, x2 - x1, y2 - y1);
    }

    private BitmapSource? Crop(Rect selection)
    {
        var pixels = ToPixels(selection);
        if (pixels.Width <= 0 || pixels.Height <= 0) return null;
        var cropped = new CroppedBitmap(_shot, pixels);
        // Materialize so the full-monitor screenshot can be released.
        var copy = new WriteableBitmap(cropped);
        copy.Freeze();
        return copy;
    }
}
