namespace NaxFolders.Core.Layout;

/// <summary>
/// Keeps serialized layout states so layout changes can be undone and redone. Files are never part of it. Each state
/// carries a mark chosen by the caller, the number of desktop renames that had happened when it was taken, so the
/// renames made since then can be applied to it again.
/// </summary>
public sealed class UndoHistory(int capacity = 50)
{
    private readonly LinkedList<(string State, long Mark)> _undo = new();
    private readonly Stack<(string State, long Mark)> _redo = new();

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    /// <summary>The mark of the state that the last Undo or Redo returned.</summary>
    public long LastMark { get; private set; }

    /// <summary>The smallest mark of any state that undo or redo can still return, or null when there is none.</summary>
    public long? OldestMark => _undo.Concat(_redo).Select(entry => (long?)entry.Mark).Min();

    /// <summary>Records the state before a change. A new change clears the redo list.</summary>
    public void Record(string stateBeforeChange, long mark = 0)
    {
        if (_undo.Last?.Value.State == stateBeforeChange) return;
        _undo.AddLast((stateBeforeChange, mark));
        while (_undo.Count > capacity) _undo.RemoveFirst();
        _redo.Clear();
    }

    /// <summary>Returns the state to go back to, remembering the current one for redo, or null when there is nothing to undo.</summary>
    public string? Undo(string currentState, long currentMark = 0)
    {
        if (_undo.Last is not { } last) return null;
        _undo.RemoveLast();
        _redo.Push((currentState, currentMark));
        LastMark = last.Value.Mark;
        return last.Value.State;
    }

    public string? Redo(string currentState, long currentMark = 0)
    {
        if (!_redo.TryPop(out var next)) return null;
        _undo.AddLast((currentState, currentMark));
        LastMark = next.Mark;
        return next.State;
    }
}
