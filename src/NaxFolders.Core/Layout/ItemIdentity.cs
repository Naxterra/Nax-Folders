namespace NaxFolders.Core.Layout;

/// <summary>A deterministic UTF-16 key shared with the native desktop position snapshot.</summary>
public static class ItemIdentity
{
    public static ulong Key(string value)
    {
        ulong hash = 14695981039346656037UL;
        foreach (char c in value)
        {
            hash = unchecked((hash ^ (byte)c) * 1099511628211UL);
            hash = unchecked((hash ^ (byte)(c >> 8)) * 1099511628211UL);
        }
        return hash;
    }

    /// <summary>Accepts only a complete snapshot of the known identities; changes require a fresh shell enumeration.</summary>
    public static Dictionary<string, (int X, int Y)>? MatchPositions(IEnumerable<string> ids, int count, IReadOnlyList<(int X, int Y)> points)
    {
        if (count < 0 || count > points.Count / 2 || points.Count != count * 2) return null;
        var keys = new Dictionary<ulong, string>();
        foreach (string id in ids) if (!keys.TryAdd(Key(id), id)) return null;
        if (keys.Count != count) return null;
        var positions = new Dictionary<string, (int X, int Y)>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < count; i++)
        {
            var hash = points[i * 2];
            ulong key = ((ulong)(uint)hash.Y << 32) | (uint)hash.X;
            if (!keys.TryGetValue(key, out string? id) || !positions.TryAdd(id, points[i * 2 + 1])) return null;
        }
        return positions;
    }
}
