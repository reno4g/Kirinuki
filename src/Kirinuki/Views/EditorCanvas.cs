using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Kirinuki.Core.Editing;

namespace Kirinuki.Views;

internal enum EditorTool { Select, Arrow, Rectangle, Line, Text, Mosaic, Blur, Crop }

/// <summary>
/// Interactive surface for one image. One canvas unit is one original-image pixel; the
/// hosting Viewbox scales it to fit. Outside crop mode only the cropped area is shown.
/// </summary>
internal sealed class EditorCanvas : Canvas
{
    private const double HandleDip = 10;
    private const double HitToleranceDip = 6;
    private const double MinDrawSize = 3;
    private const double TurnHandleDip = 26;

    /// <summary>Traced outlines keep a point every so often rather than every mouse move.</summary>
    private const double TraceStepDip = 3;

    private static readonly Brush HandleFill = Frozen(new SolidColorBrush(Colors.White));
    private static readonly Brush AccentBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x25, 0x63, 0xEB)));
    private static readonly Brush DimBrush = Frozen(new SolidColorBrush(Color.FromArgb(0x99, 0, 0, 0)));

    private enum DragMode { None, Draw, Trace, Turn, Move, Handle, CropNew, CropMove, CropHandle }

    private BitmapSource? _original;
    private EditSession? _session;
    private EditorTool _tool;
    private Annotation? _selected;

    private DragMode _drag;
    private Point _last;
    private Handle _handle;
    private List<Point>? _trace;

    // Crop draft reuses Annotation so move/handle logic is shared with rectangles.
    private Annotation? _cropDraft;

    private TextBox? _textBox;
    private Annotation? _textTarget;
    private bool _textIsNew;

    public EditorCanvas()
    {
        Background = Brushes.Transparent;
        Focusable = true;
        FocusVisualStyle = null;
        ClipToBounds = true;
        Loaded += (_, _) => ApplyDpiScale();
    }

    public event EventHandler? SelectionChanged;

    public EditSession? Session => _session;
    public BitmapSource? Original => _original;

    public string CurrentColor { get; set; } = AnnotationStyle.Colors[0];

    /// <summary>The outline new mosaic and blur areas are cut to.</summary>
    public EffectShape CurrentShape { get; set; } = EffectShape.Rectangle;
    public int StrokeLevel { get; set; } = 1;
    public int TextSizeLevel { get; set; } = 1;

    public Annotation? Selected
    {
        get => _selected;
        private set
        {
            if (ReferenceEquals(_selected, value)) return;
            _selected = value;
            SelectionChanged?.Invoke(this, EventArgs.Empty);
            InvalidateVisual();
        }
    }

    public EditorTool Tool
    {
        get => _tool;
        set
        {
            CommitText();
            _tool = value;
            _cropDraft = null;
            if (value == EditorTool.Crop && _original is not null && _session is not null)
            {
                var area = _session.Document.VisibleArea(_original.PixelWidth, _original.PixelHeight);
                _cropDraft = new Annotation { Kind = AnnotationKind.Rectangle, X1 = area.X, Y1 = area.Y, X2 = area.X + area.Width, Y2 = area.Y + area.Height };
                Selected = null;
            }
            if (value is not EditorTool.Select && value is not EditorTool.Crop) Selected = null;
            Cursor = value switch
            {
                EditorTool.Select => Cursors.Arrow,
                EditorTool.Text => Cursors.IBeam,
                _ => Cursors.Cross,
            };
            InvalidateMeasure();
            InvalidateVisual();
        }
    }

    public void Load(BitmapSource original, EditSession session)
    {
        if (_session is not null) _session.Changed -= Session_Changed;
        CancelText();
        _original = original;
        _session = session;
        _session.Changed += Session_Changed;
        _selected = null;
        Tool = EditorTool.Select;
    }

    public void Unload()
    {
        CancelText();
        if (_session is not null) _session.Changed -= Session_Changed;
        _session = null;
        _original = null;
        _selected = null;
        InvalidateMeasure();
        InvalidateVisual();
    }

    private void Session_Changed(object? sender, EventArgs e)
    {
        if (_selected is not null && _session?.Document.Annotations.Contains(_selected) != true) Selected = null;
        InvalidateMeasure();
        InvalidateVisual();
    }

    // ---- commands -------------------------------------------------------------------

    public void SetColor(string color)
    {
        CurrentColor = color;
        // A text being typed picks up the current style when it is committed (inside the undo step).
        if (_textBox is not null) _textBox.Foreground = AnnotationPainter.BrushFor(color);
        if (_selected is { IsEffect: false } target) _session?.Apply(_ => target.Color = color);
    }

    /// <summary>Picks the outline for new areas, and reshapes the selected one.</summary>
    public void SetShape(EffectShape shape)
    {
        CurrentShape = shape;
        // The traced outline is kept, so switching away and back brings it back.
        if (_selected is { IsEffect: true } target && target.Shape != shape) _session?.Apply(_ => target.Shape = shape);
    }

    public void SetStrokeLevel(int level)
    {
        StrokeLevel = level;
        if (_selected is { IsEffect: false, Kind: not AnnotationKind.Text } target) _session?.Apply(_ => target.StrokeLevel = level);
    }

    public void SetTextSizeLevel(int level)
    {
        TextSizeLevel = level;
        if (_textBox is not null) _textBox.FontSize = AnnotationStyle.TextSize(level);
        if (_selected is { Kind: AnnotationKind.Text } target) _session?.Apply(_ => target.TextSizeLevel = level);
    }

    public void DeleteSelected()
    {
        if (_selected is not { } target) return;
        _session?.Apply(d => d.Annotations.Remove(target));
        Selected = null;
    }

    public void ClearSelection() => Selected = null;

    public void ApplyCrop()
    {
        if (_cropDraft is null || _original is null || _session is null) return;
        var rect = PixelRect.FromRect(_cropDraft.Span, _original.PixelWidth, _original.PixelHeight);
        var isFull = rect == new PixelRect(0, 0, _original.PixelWidth, _original.PixelHeight);
        if (!rect.IsEmpty) _session.Apply(d => d.Crop = isFull ? null : rect);
        Tool = EditorTool.Select;
    }

    public bool IsEditingText => _textBox is not null;

    // ---- layout & rendering ---------------------------------------------------------

    private Vector Offset
    {
        get
        {
            if (_tool == EditorTool.Crop || _original is null || _session is null) return default;
            var area = _session.Document.VisibleArea(_original.PixelWidth, _original.PixelHeight);
            return new Vector(area.X, area.Y);
        }
    }

    protected override Size MeasureOverride(Size constraint)
    {
        base.MeasureOverride(constraint);
        if (_original is null || _session is null) return default;
        if (_tool == EditorTool.Crop) return new Size(_original.PixelWidth, _original.PixelHeight);
        var area = _session.Document.VisibleArea(_original.PixelWidth, _original.PixelHeight);
        return new Size(area.Width, area.Height);
    }

    /// <summary>Show image pixels 1:1 on screen when there is room, rather than 1 pixel = 1 DIP.</summary>
    private void ApplyDpiScale()
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        LayoutTransform = new ScaleTransform(1 / dpi.DpiScaleX, 1 / dpi.DpiScaleY);
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi) => ApplyDpiScale();

    /// <summary>Screen DIPs per canvas unit, so adornments keep a constant on-screen size.</summary>
    private double ViewScale
    {
        get
        {
            if (PresentationSource.FromVisual(this)?.RootVisual is not Visual root) return 1;
            var t = TransformToAncestor(root);
            var scale = (t.Transform(new Point(100, 0)) - t.Transform(new Point(0, 0))).Length / 100;
            return scale > 0 ? scale : 1;
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (_original is null || _session is null) return;
        var unit = 1 / ViewScale;
        var offset = Offset;

        dc.PushTransform(new TranslateTransform(-offset.X, -offset.Y));
        AnnotationPainter.Paint(dc, _original, _session.Document.Annotations.Where(a => !ReferenceEquals(a, _textTarget)));

        if (_tool == EditorTool.Crop && _cropDraft is not null)
        {
            var full = new Rect(0, 0, _original.PixelWidth, _original.PixelHeight);
            var crop = _cropDraft.Span;
            dc.DrawGeometry(DimBrush, null, new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(full), new RectangleGeometry(crop)));
            dc.DrawRectangle(null, new Pen(Brushes.White, 1.5 * unit) { DashStyle = new DashStyle([4, 3], 0) }, crop);
            DrawHandles(dc, _cropDraft, unit);
        }
        else if (_selected is not null && _session.Document.Annotations.Contains(_selected))
        {
            var pen = new Pen(AccentBrush, 1.5 * unit) { DashStyle = new DashStyle([4, 3], 0) };
            if (_selected.IsEffect && (_selected.Shape != EffectShape.Rectangle || _selected.IsTurned))
            {
                // Outline the shape itself, so a turned or traced area is obvious.
                dc.DrawGeometry(null, pen, EffectGeometry.Build(_selected));
            }
            else
            {
                var bounds = AnnotationGeometry.Bounds(_selected);
                bounds.Inflate(4 * unit, 4 * unit);
                dc.DrawRectangle(null, pen, bounds);
            }
            DrawHandles(dc, _selected, unit);
        }
        dc.Pop();
    }

    private static void DrawHandles(DrawingContext dc, Annotation a, double unit)
    {
        var half = HandleDip * unit / 2;
        var pen = new Pen(AccentBrush, 1.5 * unit);
        foreach (var handle in AnnotationGeometry.Handles(a))
        {
            var p = AnnotationGeometry.Position(a, handle);
            dc.DrawRectangle(HandleFill, pen, new Rect(p.X - half, p.Y - half, half * 2, half * 2));
        }

        if (AnnotationGeometry.TurnHandle(a, TurnHandleDip * unit) is not { } turn) return;
        var top = AnnotationGeometry.Position(a, new Handle(true, true));
        var other = AnnotationGeometry.Position(a, new Handle(false, true));
        dc.DrawLine(pen, new Point((top.X + other.X) / 2, (top.Y + other.Y) / 2), turn);
        dc.DrawEllipse(HandleFill, pen, turn, half, half);
    }

    // ---- mouse ----------------------------------------------------------------------

    private Point ToImage(MouseEventArgs e) => e.GetPosition(this) + Offset;

    private Point ClampToImage(Point p) =>
        _original is null ? p : new Point(Math.Clamp(p.X, 0, _original.PixelWidth), Math.Clamp(p.Y, 0, _original.PixelHeight));

    private Handle? HitHandle(Annotation a, Point p)
    {
        var reach = HandleDip / ViewScale;
        foreach (var handle in AnnotationGeometry.Handles(a))
        {
            if ((AnnotationGeometry.Position(a, handle) - p).Length <= reach) return handle;
        }
        return null;
    }

    private bool HitTurnHandle(Annotation a, Point p) =>
        AnnotationGeometry.TurnHandle(a, TurnHandleDip / ViewScale) is { } turn &&
        (turn - p).Length <= HandleDip / ViewScale;

    private Annotation? HitAnnotation(Point p) =>
        _session is null ? null : AnnotationGeometry.HitTestTopmost(_session.Document.Annotations, p, HitToleranceDip / ViewScale);

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (_session is null || _original is null) return;
        // Read before Focus(): taking focus from the text box commits it.
        var wasEditingText = _textBox is not null;
        Focus();
        CommitText();
        var p = ToImage(e);
        _last = p;
        e.Handled = true;

        switch (_tool)
        {
            case EditorTool.Select:
                if (e.ClickCount == 2 && HitAnnotation(p) is { Kind: AnnotationKind.Text } text)
                {
                    BeginTextEdit(text, p);
                    return;
                }
                if (_selected is not null && HitTurnHandle(_selected, p))
                {
                    StartDrag(DragMode.Turn);
                    return;
                }
                if (_selected is not null && HitHandle(_selected, p) is { } handle)
                {
                    _handle = handle;
                    StartDrag(DragMode.Handle);
                    return;
                }
                Selected = HitAnnotation(p);
                if (_selected is not null) StartDrag(DragMode.Move);
                return;

            case EditorTool.Text:
                if (wasEditingText) return;
                BeginTextEdit(HitAnnotation(p) is { Kind: AnnotationKind.Text } existing ? existing : null, p);
                return;

            case EditorTool.Crop:
                if (_cropDraft is null) return;
                if (HitHandle(_cropDraft, p) is { } cropHandle)
                {
                    _handle = cropHandle;
                    _drag = DragMode.CropHandle;
                }
                // A draft covering the whole image can't move, so dragging inside it starts a new one.
                else if (_cropDraft.Span.Contains(p) && _cropDraft.Span != new Rect(0, 0, _original.PixelWidth, _original.PixelHeight))
                {
                    _drag = DragMode.CropMove;
                }
                else
                {
                    var start = ClampToImage(p);
                    _cropDraft.X1 = _cropDraft.X2 = start.X;
                    _cropDraft.Y1 = _cropDraft.Y2 = start.Y;
                    _drag = DragMode.CropNew;
                }
                CaptureMouse();
                return;

            default:
                var annotation = new Annotation
                {
                    Kind = _tool switch
                    {
                        EditorTool.Arrow => AnnotationKind.Arrow,
                        EditorTool.Rectangle => AnnotationKind.Rectangle,
                        EditorTool.Line => AnnotationKind.Line,
                        EditorTool.Mosaic => AnnotationKind.Mosaic,
                        _ => AnnotationKind.Blur,
                    },
                    X1 = p.X, Y1 = p.Y, X2 = p.X, Y2 = p.Y,
                    Color = CurrentColor,
                    StrokeLevel = StrokeLevel,
                };
                if (annotation.IsEffect) annotation.Shape = CurrentShape;
                _session.BeginChange();
                _session.Document.Annotations.Add(annotation);
                _selected = annotation;
                if (annotation is { IsEffect: true, Shape: EffectShape.Freehand })
                {
                    _trace = [p];
                    _drag = DragMode.Trace;
                }
                else
                {
                    _drag = DragMode.Draw;
                }
                CaptureMouse();
                InvalidateVisual();
                return;
        }
    }

    private void StartDrag(DragMode mode)
    {
        _session?.BeginChange();
        _drag = mode;
        CaptureMouse();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_session is null) return;
        var p = ToImage(e);
        if (_drag == DragMode.None)
        {
            UpdateHoverCursor(p);
            return;
        }

        var delta = p - _last;
        switch (_drag)
        {
            case DragMode.Draw when _selected is not null:
                var end = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? Constrain(_selected, p) : p;
                _selected.X2 = end.X;
                _selected.Y2 = end.Y;
                break;
            case DragMode.Trace when _selected is not null && _trace is not null:
                if ((p - _trace[^1]).Length >= TraceStepDip / ViewScale)
                {
                    _trace.Add(p);
                    EffectGeometry.SetTraced(_selected, _trace);
                }
                break;
            case DragMode.Turn when _selected is not null:
                var angle = AnnotationGeometry.AngleTowards(_selected, p);
                // Shift steps in sixteenths of a turn, for level or neatly slanted areas.
                _selected.Angle = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? Math.Round(angle / 22.5) * 22.5 : angle;
                break;
            case DragMode.Move when _selected is not null:
                _selected.Offset(delta.X, delta.Y);
                break;
            case DragMode.Handle when _selected is not null:
                AnnotationGeometry.MoveHandle(_selected, _handle, p);
                break;
            case DragMode.CropNew when _cropDraft is not null:
                var c = ClampToImage(p);
                _cropDraft.X2 = c.X;
                _cropDraft.Y2 = c.Y;
                break;
            case DragMode.CropHandle when _cropDraft is not null:
                AnnotationGeometry.MoveHandle(_cropDraft, _handle, ClampToImage(p));
                break;
            case DragMode.CropMove when _cropDraft is not null && _original is not null:
                var span = _cropDraft.Span;
                var dx = Math.Clamp(delta.X, -span.Left, _original.PixelWidth - span.Right);
                var dy = Math.Clamp(delta.Y, -span.Top, _original.PixelHeight - span.Bottom);
                _cropDraft.Offset(dx, dy);
                p = _last + new Vector(dx, dy);
                break;
        }
        _last = p;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (_drag != DragMode.None) ReleaseMouseCapture();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        EndDrag();
    }

    private void EndDrag()
    {
        var mode = _drag;
        _drag = DragMode.None;
        if (_session is null) return;
        switch (mode)
        {
            case DragMode.Draw when _selected is not null:
                var span = _selected.Span;
                var tooSmall = _selected.IsLineLike
                    ? (_selected.P2 - _selected.P1).Length < MinDrawSize
                    : span.Width < MinDrawSize || span.Height < MinDrawSize;
                if (tooSmall)
                {
                    _session.CancelChange();
                    Selected = null;
                }
                else
                {
                    _session.CommitChange();
                    SelectionChanged?.Invoke(this, EventArgs.Empty);
                }
                break;
            case DragMode.Trace when _selected is not null:
                var traced = _trace;
                _trace = null;
                // Fewer than three points is a tap, not an outline.
                if (traced is null || traced.Count < 3 || AnnotationGeometry.Bounds(_selected) is { } b &&
                    (b.Width < MinDrawSize || b.Height < MinDrawSize))
                {
                    _session.CancelChange();
                    Selected = null;
                }
                else
                {
                    _session.CommitChange();
                    SelectionChanged?.Invoke(this, EventArgs.Empty);
                }
                break;
            case DragMode.Move:
            case DragMode.Handle:
            case DragMode.Turn:
                _session.CommitChange();
                break;
            case DragMode.CropNew when _cropDraft is not null && _original is not null:
                // A click without a drag keeps nothing selected: fall back to the whole image.
                var s = _cropDraft.Span;
                if (s.Width < MinDrawSize || s.Height < MinDrawSize)
                {
                    _cropDraft.X1 = 0; _cropDraft.Y1 = 0;
                    _cropDraft.X2 = _original.PixelWidth; _cropDraft.Y2 = _original.PixelHeight;
                }
                break;
        }
        InvalidateVisual();
    }

    private void UpdateHoverCursor(Point p)
    {
        if (_tool == EditorTool.Select)
        {
            Cursor = _selected is not null && HitTurnHandle(_selected, p) ? Cursors.Hand
                : _selected is not null && HitHandle(_selected, p) is not null ? Cursors.SizeNWSE
                : HitAnnotation(p) is not null ? Cursors.SizeAll
                : Cursors.Arrow;
        }
        else if (_tool == EditorTool.Crop && _cropDraft is not null && _original is not null)
        {
            var movable = _cropDraft.Span != new Rect(0, 0, _original.PixelWidth, _original.PixelHeight);
            Cursor = HitHandle(_cropDraft, p) is not null ? Cursors.SizeNWSE
                : movable && _cropDraft.Span.Contains(p) ? Cursors.SizeAll
                : Cursors.Cross;
        }
    }

    /// <summary>Shift-drag: 45° steps for lines and arrows, squares for boxes.</summary>
    private static Point Constrain(Annotation a, Point p)
    {
        var v = p - a.P1;
        if (a.IsLineLike)
        {
            var angle = Math.Round(Math.Atan2(v.Y, v.X) / (Math.PI / 4)) * (Math.PI / 4);
            return a.P1 + new Vector(Math.Cos(angle), Math.Sin(angle)) * v.Length;
        }
        var side = Math.Max(Math.Abs(v.X), Math.Abs(v.Y));
        return a.P1 + new Vector(Math.Sign(v.X) * side, Math.Sign(v.Y) * side);
    }

    // ---- text -----------------------------------------------------------------------

    private void BeginTextEdit(Annotation? existing, Point p)
    {
        _textIsNew = existing is null;
        _textTarget = existing ?? new Annotation
        {
            Kind = AnnotationKind.Text,
            X1 = p.X, Y1 = p.Y, X2 = p.X, Y2 = p.Y,
            Color = CurrentColor,
            TextSizeLevel = TextSizeLevel,
        };
        if (existing is not null)
        {
            CurrentColor = existing.Color;
            TextSizeLevel = existing.TextSizeLevel;
        }
        Selected = null;

        var box = new TextBox
        {
            Text = existing?.Text ?? "",
            FontFamily = new FontFamily("Yu Gothic UI"),
            FontWeight = FontWeights.Bold,
            FontSize = AnnotationStyle.TextSize(_textTarget.TextSizeLevel),
            Foreground = AnnotationPainter.BrushFor(_textTarget.Color),
            Background = new SolidColorBrush(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF)),
            BorderBrush = AccentBrush,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(0),
            MinWidth = 60,
            AcceptsReturn = true,
            CaretBrush = AccentBrush,
        };
        // TextBox chrome adds ~3px before the glyphs; shift so the committed text lands where it was typed.
        var offset = Offset;
        SetLeft(box, _textTarget.X1 - offset.X - 3);
        SetTop(box, _textTarget.Y1 - offset.Y - 1);
        box.PreviewKeyDown += TextBox_PreviewKeyDown;
        box.LostKeyboardFocus += (_, _) => CommitText();
        _textBox = box;
        Children.Add(box);
        Dispatcher.BeginInvoke(() =>
        {
            box.Focus();
            box.CaretIndex = box.Text.Length;
        }, System.Windows.Threading.DispatcherPriority.Input);
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        InvalidateVisual();
    }

    private void TextBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            e.Handled = true;
            CommitText();
            Focus();
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CancelText();
            Focus();
        }
    }

    public void CommitText()
    {
        if (_textBox is not { } box || _textTarget is not { } target || _session is null) return;
        _textBox = null;
        _textTarget = null;
        Children.Remove(box);
        var text = box.Text.TrimEnd();

        if (_textIsNew)
        {
            if (text.Length > 0)
            {
                _session.Apply(d =>
                {
                    target.Text = text;
                    target.Color = CurrentColor;
                    target.TextSizeLevel = TextSizeLevel;
                    d.Annotations.Add(target);
                });
            }
        }
        else if (text.Length == 0)
        {
            _session.Apply(d => d.Annotations.Remove(target));
        }
        else
        {
            _session.Apply(_ =>
            {
                target.Text = text;
                target.Color = CurrentColor;
                target.TextSizeLevel = TextSizeLevel;
            });
        }
        InvalidateVisual();
    }

    private void CancelText()
    {
        if (_textBox is not { } box) return;
        _textBox = null;
        _textTarget = null;
        Children.Remove(box);
        InvalidateVisual();
    }

    private static T Frozen<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
