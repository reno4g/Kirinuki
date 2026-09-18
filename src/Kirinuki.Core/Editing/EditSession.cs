namespace Kirinuki.Core.Editing;

/// <summary>
/// Snapshot-based undo/redo. Interactive edits (drags) call <see cref="BeginChange"/> on
/// mouse down, mutate <see cref="Document"/> live, then <see cref="CommitChange"/> on mouse up;
/// a change that ends up identical to its snapshot leaves no undo entry.
/// </summary>
public sealed class EditSession
{
    private readonly Stack<EditDocument> _undo = new();
    private readonly Stack<EditDocument> _redo = new();
    private readonly string _initialJson;
    private EditDocument? _pending;

    public EditSession(EditDocument document)
    {
        Document = document;
        _initialJson = EditStore.Serialize(document);
    }

    public EditDocument Document { get; private set; }

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public bool IsDirty => EditStore.Serialize(Document) != _initialJson;

    public event EventHandler? Changed;

    public void BeginChange() => _pending ??= Document.Clone();

    public void CommitChange()
    {
        if (_pending is null) return;
        var before = _pending;
        _pending = null;
        if (EditStore.Serialize(before) == EditStore.Serialize(Document)) return;
        _undo.Push(before);
        _redo.Clear();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Restores the snapshot taken by <see cref="BeginChange"/>.</summary>
    public void CancelChange()
    {
        if (_pending is null) return;
        Document = _pending;
        _pending = null;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Apply(Action<EditDocument> change)
    {
        BeginChange();
        change(Document);
        CommitChange();
    }

    public void Undo()
    {
        if (!CanUndo) return;
        _redo.Push(Document);
        Document = _undo.Pop();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Redo()
    {
        if (!CanRedo) return;
        _undo.Push(Document);
        Document = _redo.Pop();
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
