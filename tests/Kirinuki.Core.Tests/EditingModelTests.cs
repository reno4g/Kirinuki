using System.Windows;
using Kirinuki.Core.Editing;

namespace Kirinuki.Core.Tests;

public class EditSessionTests
{
    private static Annotation Rect(double x) => new() { Kind = AnnotationKind.Rectangle, X1 = x, Y1 = 0, X2 = x + 10, Y2 = 10 };

    [Fact]
    public void Apply_then_undo_and_redo()
    {
        var session = new EditSession(new EditDocument());

        session.Apply(d => d.Annotations.Add(Rect(0)));
        Assert.Single(session.Document.Annotations);
        Assert.True(session.CanUndo);

        session.Undo();
        Assert.Empty(session.Document.Annotations);
        Assert.True(session.CanRedo);

        session.Redo();
        Assert.Single(session.Document.Annotations);
    }

    [Fact]
    public void New_change_clears_redo()
    {
        var session = new EditSession(new EditDocument());
        session.Apply(d => d.Annotations.Add(Rect(0)));
        session.Undo();

        session.Apply(d => d.Annotations.Add(Rect(5)));

        Assert.False(session.CanRedo);
    }

    [Fact]
    public void Interactive_change_that_ends_where_it_started_leaves_no_undo_entry()
    {
        var document = new EditDocument();
        document.Annotations.Add(Rect(0));
        var session = new EditSession(document);

        session.BeginChange();
        session.Document.Annotations[0].Offset(5, 5);
        session.Document.Annotations[0].Offset(-5, -5);
        session.CommitChange();

        Assert.False(session.CanUndo);
        Assert.False(session.IsDirty);
    }

    [Fact]
    public void Undo_restores_state_from_before_an_interactive_drag()
    {
        var document = new EditDocument();
        document.Annotations.Add(Rect(0));
        var session = new EditSession(document);

        session.BeginChange();
        session.Document.Annotations[0].Offset(3, 0);
        session.Document.Annotations[0].Offset(3, 0);
        session.CommitChange();
        session.Undo();

        Assert.Equal(0, session.Document.Annotations[0].X1);
    }

    [Fact]
    public void CancelChange_restores_snapshot()
    {
        var session = new EditSession(new EditDocument());
        session.BeginChange();
        session.Document.Crop = new PixelRect(1, 1, 5, 5);

        session.CancelChange();

        Assert.Null(session.Document.Crop);
        Assert.False(session.CanUndo);
    }

    [Fact]
    public void IsDirty_tracks_difference_from_initial_state()
    {
        var session = new EditSession(new EditDocument());
        Assert.False(session.IsDirty);

        session.Apply(d => d.Crop = new PixelRect(0, 0, 2, 2));
        Assert.True(session.IsDirty);

        session.Undo();
        Assert.False(session.IsDirty);
    }
}

public class EditStoreTests
{
    [Fact]
    public void Save_and_load_round_trip()
    {
        using var temp = new TempFolder();
        var path = Path.Combine(temp.Path, "sub", "x.edit.json");
        var document = new EditDocument { Crop = new PixelRect(1, 2, 30, 40) };
        document.Annotations.Add(new Annotation { Kind = AnnotationKind.Text, X1 = 5, Y1 = 6, Text = "こんにちは", Color = "#1E88E5", TextSizeLevel = 2 });

        EditStore.Save(path, document);
        var loaded = EditStore.Load(path);

        Assert.NotNull(loaded);
        Assert.Equal(EditStore.Serialize(document), EditStore.Serialize(loaded));
        Assert.Contains("\"Text\"", File.ReadAllText(path));
        Assert.DoesNotContain("IsEmpty", File.ReadAllText(path));
        Assert.DoesNotContain("Span", File.ReadAllText(path));
    }

    [Fact]
    public void Missing_file_loads_as_null()
    {
        using var temp = new TempFolder();
        Assert.Null(EditStore.Load(Path.Combine(temp.Path, "none.json")));
    }

    [Fact]
    public void Corrupt_file_loads_as_null()
    {
        using var temp = new TempFolder();
        var path = Path.Combine(temp.Path, "bad.json");
        File.WriteAllText(path, "{ not json");
        Assert.Null(EditStore.Load(path));
    }
}

public class AnnotationGeometryTests
{
    [Fact]
    public void Line_is_hit_near_the_segment_only()
    {
        var line = new Annotation { Kind = AnnotationKind.Line, X1 = 0, Y1 = 0, X2 = 100, Y2 = 0, StrokeLevel = 0 };

        Assert.True(AnnotationGeometry.HitTest(line, new Point(50, 4), tolerance: 3));
        Assert.False(AnnotationGeometry.HitTest(line, new Point(50, 10), tolerance: 3));
        Assert.False(AnnotationGeometry.HitTest(line, new Point(110, 0), tolerance: 3));
    }

    [Fact]
    public void Rectangle_is_hit_on_border_but_not_in_middle()
    {
        var rect = new Annotation { Kind = AnnotationKind.Rectangle, X1 = 0, Y1 = 0, X2 = 100, Y2 = 100, StrokeLevel = 0 };

        Assert.True(AnnotationGeometry.HitTest(rect, new Point(1, 50), 3));
        Assert.False(AnnotationGeometry.HitTest(rect, new Point(50, 50), 3));
    }

    [Fact]
    public void Mosaic_is_hit_anywhere_inside()
    {
        var mosaic = new Annotation { Kind = AnnotationKind.Mosaic, X1 = 10, Y1 = 10, X2 = 0, Y2 = 0 };
        Assert.True(AnnotationGeometry.HitTest(mosaic, new Point(5, 5), 0));
    }

    [Fact]
    public void Topmost_wins_when_annotations_overlap()
    {
        var bottom = new Annotation { Kind = AnnotationKind.Mosaic, X1 = 0, Y1 = 0, X2 = 10, Y2 = 10 };
        var top = new Annotation { Kind = AnnotationKind.Blur, X1 = 0, Y1 = 0, X2 = 10, Y2 = 10 };

        Assert.Same(top, AnnotationGeometry.HitTestTopmost([bottom, top], new Point(5, 5), 0));
        Assert.Null(AnnotationGeometry.HitTestTopmost([bottom, top], new Point(50, 50), 0));
    }

    [Fact]
    public void Rectangle_corner_handle_moves_only_its_coordinates()
    {
        var rect = new Annotation { Kind = AnnotationKind.Rectangle, X1 = 0, Y1 = 0, X2 = 10, Y2 = 10 };
        var topRight = new Handle(UsesX1: false, UsesY1: true);

        AnnotationGeometry.MoveHandle(rect, topRight, new Point(20, -5));

        Assert.Equal((0d, -5d, 20d, 10d), (rect.X1, rect.Y1, rect.X2, rect.Y2));
        Assert.Equal(4, AnnotationGeometry.Handles(rect).Count);
    }

    [Fact]
    public void Text_has_no_handles_and_is_hit_inside_its_bounds() => TestImages.RunSta(() =>
    {
        var text = new Annotation { Kind = AnnotationKind.Text, X1 = 10, Y1 = 10, Text = "abc" };

        Assert.Empty(AnnotationGeometry.Handles(text));
        Assert.True(AnnotationGeometry.HitTest(text, new Point(15, 20), 0));
        Assert.False(AnnotationGeometry.HitTest(text, new Point(5, 5), 0));
    });

    [Fact]
    public void Visible_area_is_whole_image_without_crop_and_clamped_with_crop()
    {
        var document = new EditDocument();
        Assert.Equal(new PixelRect(0, 0, 50, 40), document.VisibleArea(50, 40));

        document.Crop = new PixelRect(40, 30, 100, 100);
        Assert.Equal(new PixelRect(40, 30, 10, 10), document.VisibleArea(50, 40));
    }
}
