using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Kirinuki.Core.Editing;
using Kirinuki.Core.Library;
using Kirinuki.Shell;

namespace Kirinuki.Views;

internal partial class EditorView : UserControl
{
    private const string CommonHint = "Ctrl+Z 元に戻す ・ Ctrl+S 完了 ・ Esc 閉じる";

    private CaptureItem? _item;
    private CaptureStore? _store;
    private bool _syncingToolbar;

    public EditorView()
    {
        InitializeComponent();
        foreach (var color in AnnotationStyle.Colors)
        {
            var swatch = new RadioButton
            {
                Style = (Style)FindResource("Swatch"),
                GroupName = "Color",
                Tag = AnnotationPainter.BrushFor(color),
                DataContext = color,
                ToolTip = color,
            };
            swatch.Checked += Color_Checked;
            ColorPanel.Children.Add(swatch);
        }
        Canvas.SelectionChanged += (_, _) => SyncToolbarToSelection();
    }

    /// <summary>true when saved, false when closed without saving.</summary>
    public event EventHandler<bool>? Finished;

    public bool IsOpen => _item is not null;

    public void Open(CaptureItem item, CaptureStore store)
    {
        var originalPath = store.OriginalPath(item);
        var hasOriginal = File.Exists(originalPath);
        var original = CaptureStore.LoadBitmap(hasOriginal ? originalPath : item.FullPath);
        // Edits only make sense against the original they were made on.
        var document = hasOriginal ? EditStore.Load(store.EditPath(item)) ?? new EditDocument() : new EditDocument();

        var session = new EditSession(document);
        session.Changed += (_, _) => UpdateUndoButtons();
        _item = item;
        _store = store;
        Canvas.Load(original, session);
        SetTool(EditorTool.Select);
        SelectColor(Canvas.CurrentColor);
        SelectStroke(Canvas.StrokeLevel);
        SelectTextSize(Canvas.TextSizeLevel);
        SelectShape(Canvas.CurrentShape);
        UpdateUndoButtons();
        Focus();
    }

    /// <summary>Asks before discarding changes; returns false if the user wants to keep editing.</summary>
    public bool TryClose()
    {
        if (!IsOpen) return true;
        Canvas.CommitText();
        if (Canvas.Session?.IsDirty == true &&
            MessageBox.Show(Window.GetWindow(this), "変更を保存せずに閉じますか？", "Kirinuki", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
        {
            return false;
        }
        Close(saved: false);
        return true;
    }

    private void Save()
    {
        if (_item is null || _store is null || Canvas.Session is not { } session || Canvas.Original is not { } original) return;
        if (Canvas.Tool == EditorTool.Crop) Canvas.ApplyCrop();
        Canvas.CommitText();
        try
        {
            _store.EnsureFolder();
            var originalPath = _store.OriginalPath(_item);
            if (!File.Exists(originalPath)) File.Copy(_item.FullPath, originalPath);
            var rendered = EditRenderer.Render(original, session.Document);
            CaptureStore.WritePng(rendered, _item.FullPath);
            EditStore.Save(_store.EditPath(_item), session.Document);
            ClipboardHelper.TrySetImage(rendered);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Error($"edit save failed: {_item.FullPath}", e);
            MessageBox.Show(Window.GetWindow(this), $"保存できませんでした。\n{e.Message}", "Kirinuki", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        Close(saved: true);
    }

    private void Close(bool saved)
    {
        Canvas.Unload();
        _item = null;
        _store = null;
        Finished?.Invoke(this, saved);
    }

    // ---- toolbar ----------------------------------------------------------------------

    private void SetTool(EditorTool tool)
    {
        foreach (var button in ToolPanel.Children.OfType<RadioButton>())
        {
            if ((string)button.Tag == tool.ToString()) button.IsChecked = true;
        }
        Canvas.Tool = tool;
        SetHint(tool);
    }

    /// <summary>The line at the bottom; it depends on the tool and on the chosen shape.</summary>
    private void SetHint(EditorTool tool)
    {
        HintText.Text = tool switch
        {
            EditorTool.Select => "クリックで選択 ・ ドラッグで移動 ・ 角をドラッグで変形 ・ Delete で削除 ・ テキストはダブルクリックで編集",
            EditorTool.Arrow or EditorTool.Line => "ドラッグで描画（Shift で 45° 単位）",
            EditorTool.Rectangle => "ドラッグで描画（Shift で正方形）",
            EditorTool.Text => "クリックした位置に入力 ・ Enter で確定 ・ Shift+Enter で改行",
            EditorTool.Mosaic or EditorTool.Blur => Canvas.CurrentShape switch
            {
                EffectShape.Freehand => "隠したいものをなぞって囲む",
                EffectShape.Ellipse => "隠したい範囲をドラッグ（まる）",
                _ => "隠したい範囲をドラッグ ・ 選んでから上のハンドルで斜めにできます",
            },
            EditorTool.Crop => "残す範囲をドラッグ ・ Enter で確定 ・ Esc で取り消し",
            _ => "",
        } + "　｜　" + CommonHint;
    }

    private void Tool_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string tag } && Enum.TryParse<EditorTool>(tag, out var tool) && Canvas.Tool != tool)
        {
            SetTool(tool);
            Canvas.Focus();
        }
    }

    private void Color_Checked(object sender, RoutedEventArgs e)
    {
        if (_syncingToolbar || sender is not RadioButton { DataContext: string color }) return;
        Canvas.SetColor(color);
    }

    private void Stroke_Checked(object sender, RoutedEventArgs e)
    {
        if (_syncingToolbar || sender is not RadioButton { Tag: string tag }) return;
        Canvas.SetStrokeLevel(int.Parse(tag));
    }

    private void Shape_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: string tag } || !Enum.TryParse<EffectShape>(tag, out var shape)) return;
        if (!_syncingToolbar) Canvas.SetShape(shape);
        SetHint(Canvas.Tool);
    }

    private void Size_Checked(object sender, RoutedEventArgs e)
    {
        if (_syncingToolbar || sender is not RadioButton { Tag: string tag }) return;
        Canvas.SetTextSizeLevel(int.Parse(tag));
    }

    /// <summary>Selecting an item shows its style, so the next change applies to it.</summary>
    private void SyncToolbarToSelection()
    {
        if (Canvas.Selected is not { } selected) return;
        _syncingToolbar = true;
        try
        {
            if (!selected.IsEffect)
            {
                Canvas.CurrentColor = selected.Color;
                SelectColor(selected.Color);
            }
            else
            {
                Canvas.CurrentShape = selected.Shape;
                SelectShape(selected.Shape);
            }
            if (selected.Kind == AnnotationKind.Text)
            {
                Canvas.TextSizeLevel = selected.TextSizeLevel;
                SelectTextSize(selected.TextSizeLevel);
            }
            else if (!selected.IsEffect)
            {
                Canvas.StrokeLevel = selected.StrokeLevel;
                SelectStroke(selected.StrokeLevel);
            }
        }
        finally
        {
            _syncingToolbar = false;
        }
    }

    private void SelectColor(string color)
    {
        foreach (var swatch in ColorPanel.Children.OfType<RadioButton>())
        {
            swatch.IsChecked = string.Equals((string)swatch.DataContext, color, StringComparison.OrdinalIgnoreCase);
        }
    }

    private void SelectShape(EffectShape shape) => ((ToggleButton)FindName($"Shape{(int)shape}")).IsChecked = true;

    private void SelectStroke(int level) => ((ToggleButton)FindName($"Stroke{level}")).IsChecked = true;

    private void SelectTextSize(int level) => ((ToggleButton)FindName($"Size{level}")).IsChecked = true;

    private void UpdateUndoButtons()
    {
        UndoButton.IsEnabled = Canvas.Session?.CanUndo == true;
        RedoButton.IsEnabled = Canvas.Session?.CanRedo == true;
    }

    private void Undo_Click(object sender, RoutedEventArgs e) => Canvas.Session?.Undo();
    private void Redo_Click(object sender, RoutedEventArgs e) => Canvas.Session?.Redo();
    private void Save_Click(object sender, RoutedEventArgs e) => Save();
    private void Cancel_Click(object sender, RoutedEventArgs e) => TryClose();

    // ---- keyboard ---------------------------------------------------------------------

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (!IsOpen || e.Handled || Keyboard.FocusedElement is TextBox) return;

        var modifiers = Keyboard.Modifiers;
        var ctrl = modifiers == ModifierKeys.Control;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        e.Handled = true;
        switch (key)
        {
            case Key.Z when ctrl: Canvas.Session?.Undo(); break;
            case Key.Y when ctrl: Canvas.Session?.Redo(); break;
            case Key.Z when modifiers == (ModifierKeys.Control | ModifierKeys.Shift): Canvas.Session?.Redo(); break;
            case Key.S when ctrl: Save(); break;
            case Key.Delete or Key.Back: Canvas.DeleteSelected(); break;
            case Key.Enter when Canvas.Tool == EditorTool.Crop: Canvas.ApplyCrop(); SetTool(EditorTool.Select); break;
            case Key.Escape:
                if (Canvas.Tool == EditorTool.Crop) SetTool(EditorTool.Select);
                else if (Canvas.Selected is not null) Canvas.ClearSelection();
                else TryClose();
                break;
            case Key.V when modifiers == ModifierKeys.None: SetTool(EditorTool.Select); break;
            case Key.A when modifiers == ModifierKeys.None: SetTool(EditorTool.Arrow); break;
            case Key.R when modifiers == ModifierKeys.None: SetTool(EditorTool.Rectangle); break;
            case Key.L when modifiers == ModifierKeys.None: SetTool(EditorTool.Line); break;
            case Key.T when modifiers == ModifierKeys.None: SetTool(EditorTool.Text); break;
            case Key.M when modifiers == ModifierKeys.None: SetTool(EditorTool.Mosaic); break;
            case Key.B when modifiers == ModifierKeys.None: SetTool(EditorTool.Blur); break;
            case Key.C when modifiers == ModifierKeys.None: SetTool(EditorTool.Crop); break;
            default: e.Handled = false; break;
        }
    }
}
