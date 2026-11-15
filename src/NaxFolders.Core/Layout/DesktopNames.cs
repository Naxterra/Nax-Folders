namespace NaxFolders.Core.Layout;

/// <summary>
/// The names that exist in the desktop folders right now, kept current by every file system event. A rename has to know
/// whether its new name was taken until that moment, and Explorer's last icon reading is often older than the events or
/// missing, so the answer comes from this list instead. It also follows recent renames for a short time, so a save that
/// first moves the original to a backup name, writes a new file under the original name and then deletes the backup can
/// give the original its place back.
/// </summary>
public sealed class DesktopNames
{
    /// <summary>How long a rename away from a name is followed for the backup save pattern.</summary>
    public static readonly TimeSpan BackupWindow = TimeSpan.FromSeconds(30);

    private sealed class Move(string from, string to, DateTime at)
    {
        public string From { get; } = from;
        public string To { get; } = to;
        public DateTime At { get; } = at;
        /// <summary>A new file has taken the name the original left.</summary>
        public bool Refilled { get; set; }
    }

    private HashSet<string> _present = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Move> _moves = [];
    private readonly Dictionary<string, DateTime> _fresh = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTime> _deleted = new(StringComparer.OrdinalIgnoreCase);
    private List<Action<HashSet<string>>>? _sinceListing;
    private long _listing;
    private bool _listed;

    /// <summary>
    /// False until a listing of the folders has completed, and again while a new one runs after lost events. A listing
    /// may already contain the result of an event that is handled after it, so no rename is judged against it then.
    /// </summary>
    public bool IsKnown => _listed && _sinceListing is null;

    public bool Contains(string id) => _present.Contains(id);

    /// <summary>
    /// Starts a listing of the folders. Every event from now on is also recorded, so the result of the listing can be
    /// brought up to date when it arrives. Renames followed so far are dropped, because events may have been lost.
    /// </summary>
    public long BeginListing()
    {
        _sinceListing = [];
        _moves.Clear();
        _fresh.Clear();
        _deleted.Clear();
        return ++_listing;
    }

    /// <summary>
    /// Takes the result of the listing that <paramref name="listing"/> started and applies the events recorded since it
    /// began. Each event fixes whether the names it touches exist, so applying them in order gives the current state
    /// whatever moment the listing saw. The result of a listing that a newer one replaced is ignored.
    /// </summary>
    public void CompleteListing(long listing, IEnumerable<string> ids)
    {
        if (listing != _listing || _sinceListing is null) return;
        var present = new HashSet<string>(ids, StringComparer.OrdinalIgnoreCase);
        foreach (Action<HashSet<string>> change in _sinceListing) change(present);
        _present = present;
        _sinceListing = null;
        _listed = true;
    }

    public void Created(string id, DateTime now)
    {
        Change(present => present.Add(id));
        Prune(now);
        _deleted.Remove(id);
        _fresh[id] = now;
        foreach (Move move in _moves.Where(move => Same(move.From, id))) move.Refilled = true;
    }

    /// <summary>
    /// Returns whether the new name was taken until this rename replaced that file, or null while the list is not known.
    /// </summary>
    public bool? Renamed(string oldId, string newId, DateTime now)
    {
        bool caseOnly = Same(oldId, newId);
        bool? replacesExisting = IsKnown ? !caseOnly && _present.Contains(newId) : null;
        Change(present => { present.Remove(oldId); present.Add(newId); });
        Prune(now);
        if (caseOnly) return replacesExisting;
        bool fresh = _fresh.Remove(oldId);
        // Some programs cannot rename over a file: they delete the original and then rename the new file to its name.
        // A file that was just created and takes a name deleted a moment ago replaces that file, as a save does.
        if (_deleted.Remove(newId) && fresh && replacesExisting == false) replacesExisting = true;
        // A backup that is renamed again, an original name that moves on, a rename onto the backup and a file that is not
        // new taking the original name all end the pattern.
        _moves.RemoveAll(move => Same(move.To, oldId) || Same(move.From, oldId) || Same(move.To, newId) || (Same(move.From, newId) && !fresh));
        foreach (Move move in _moves.Where(move => Same(move.From, newId))) move.Refilled = true;
        _moves.Add(new Move(oldId, newId, now));
        return replacesExisting;
    }

    /// <summary>
    /// Records a deletion. When the deleted name is a backup that took a file from another name a moment ago, and a new
    /// file has taken that other name since, this was a save through a backup copy: the method returns the rename that
    /// gives the original name its place back. Otherwise it returns null.
    /// </summary>
    public (string OldId, string NewId)? Deleted(string id, DateTime now)
    {
        Change(present => present.Remove(id));
        Prune(now);
        _fresh.Remove(id);
        _deleted[id] = now;
        Move? backup = _moves.LastOrDefault(move => Same(move.To, id) && move.Refilled);
        _moves.RemoveAll(move => Same(move.To, id) || Same(move.From, id));
        return backup is null ? null : (id, backup.From);
    }

    private void Change(Action<HashSet<string>> change)
    {
        change(_present);
        _sinceListing?.Add(change);
    }

    private void Prune(DateTime now)
    {
        _moves.RemoveAll(move => now - move.At > BackupWindow || move.At > now);
        foreach (var recent in new[] { _fresh, _deleted })
            foreach (string id in recent.Where(pair => now - pair.Value > BackupWindow || pair.Value > now).Select(pair => pair.Key).ToList()) recent.Remove(id);
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
