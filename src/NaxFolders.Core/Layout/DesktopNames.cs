namespace NaxFolders.Core.Layout;

/// <summary>
/// The names that exist in the desktop folders right now, kept current by every file system event. A rename has to know
/// whether its new name was taken until that moment, and Explorer's last icon reading is often older than the events or
/// missing, so the answer comes from this list instead. It also remembers recent renames for a short time, so a save that
/// first moves the original to a backup name and then deletes that backup can give the original's place back.
/// </summary>
public sealed class DesktopNames
{
    /// <summary>How long a rename away from a name is remembered for the backup save pattern.</summary>
    public static readonly TimeSpan BackupWindow = TimeSpan.FromSeconds(30);

    private readonly HashSet<string> _present = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(string From, string To, DateTime At)> _movedAway = [];

    public bool Contains(string id) => _present.Contains(id);

    /// <summary>Starts over from a listing of the folders, for example after the watcher lost events.</summary>
    public void Reset(IEnumerable<string> ids)
    {
        _present.Clear();
        _present.UnionWith(ids);
        _movedAway.Clear();
    }

    public void Created(string id) => _present.Add(id);

    /// <summary>Returns true when the new name was taken until this rename replaced that file.</summary>
    public bool Renamed(string oldId, string newId, DateTime now)
    {
        bool caseOnly = string.Equals(oldId, newId, StringComparison.OrdinalIgnoreCase);
        bool replacesExisting = !caseOnly && _present.Contains(newId);
        _present.Remove(oldId);
        _present.Add(newId);
        Prune(now);
        if (!caseOnly) _movedAway.Add((oldId, newId, now));
        return replacesExisting;
    }

    /// <summary>
    /// Records a deletion. When the deleted name received a file that was renamed away from another name a moment ago,
    /// and a file with that other name exists again, this was a save through a backup copy: the method returns the rename
    /// that gives the original name its place back. Otherwise it returns null.
    /// </summary>
    public (string OldId, string NewId)? Deleted(string id, DateTime now)
    {
        _present.Remove(id);
        Prune(now);
        int index = _movedAway.FindLastIndex(move => string.Equals(move.To, id, StringComparison.OrdinalIgnoreCase));
        if (index < 0) return null;
        (string from, _, _) = _movedAway[index];
        _movedAway.RemoveAt(index);
        return _present.Contains(from) ? (id, from) : null;
    }

    private void Prune(DateTime now) => _movedAway.RemoveAll(move => now - move.At > BackupWindow || move.At > now);
}
