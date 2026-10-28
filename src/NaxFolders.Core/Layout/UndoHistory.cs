namespace NaxFolders.Core.Layout;

/// <summary>Keeps serialized layout states so layout changes can be undone and redone. Files are never part of it.</summary>
public sealed class UndoHistory(int capacity = 50)
{
    private readonly LinkedList<string> _undo = new();
    private readonly Stack<string> _redo = new();

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    /// <summary>Records the state before a change. A new change clears the redo list.</summary>
    public void Record(string stateBeforeChange)
    {
        if (_undo.Last?.Value == stateBeforeChange) return;
        _undo.AddLast(stateBeforeChange);
        while (_undo.Count > capacity) _undo.RemoveFirst();
        _redo.Clear();
    }

    /// <summary>Returns the state to go back to, remembering the current one for redo, or null when there is nothing to undo.</summary>
    public string? Undo(string currentState)
    {
        if (_undo.Last is not { } last) return null;
        _undo.RemoveLast();
        _redo.Push(currentState);
        return last.Value;
    }

    public string? Redo(string currentState)
    {
        if (!_redo.TryPop(out string? next)) return null;
        _undo.AddLast(currentState);
        return next;
    }
}
