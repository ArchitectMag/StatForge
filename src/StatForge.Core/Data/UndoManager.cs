namespace StatForge.Core.Data;

public interface IUndoableAction
{
    string Description { get; }
    void Do();
    void Undo();
}

public sealed class DelegateAction(string description, Action @do, Action undo) : IUndoableAction
{
    public string Description { get; } = description;
    public void Do() => @do();
    public void Undo() => undo();
}

/// <summary>Undo/redo stack for Data Editor edits (Ctrl+Z / Ctrl+Y).</summary>
public sealed class UndoManager
{
    private readonly Stack<IUndoableAction> _undo = new();
    private readonly Stack<IUndoableAction> _redo = new();

    public int Limit { get; set; } = 200;
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public string? UndoDescription => CanUndo ? _undo.Peek().Description : null;
    public string? RedoDescription => CanRedo ? _redo.Peek().Description : null;

    public event EventHandler? StateChanged;

    public void Execute(IUndoableAction action)
    {
        action.Do();
        _undo.Push(action);
        _redo.Clear();
        Trim();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Undo()
    {
        if (!CanUndo) return;
        var a = _undo.Pop();
        a.Undo();
        _redo.Push(a);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Redo()
    {
        if (!CanRedo) return;
        var a = _redo.Pop();
        a.Do();
        _undo.Push(a);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Number of actions that can be undone.</summary>
    public int Depth => _undo.Count;

    /// <summary>
    /// Undoes actions until <see cref="Depth"/> equals <paramref name="depth"/> and forgets them (no redo).
    /// Used by TEMPORARY: temporary transformations vanish after the next procedure.
    /// </summary>
    public void RollbackTo(int depth)
    {
        if (_undo.Count <= depth) return;
        while (_undo.Count > depth) _undo.Pop().Undo();
        _redo.Clear();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Trim()
    {
        if (_undo.Count <= Limit) return;
        var keep = _undo.Take(Limit).Reverse().ToList();
        _undo.Clear();
        foreach (var a in keep) _undo.Push(a);
    }
}
