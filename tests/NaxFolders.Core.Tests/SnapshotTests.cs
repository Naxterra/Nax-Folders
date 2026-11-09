using NaxFolders.Core.Layout;

internal static class SnapshotTests
{
    private static (int X, int Y) Packed(string id)
    {
        ulong key = ItemIdentity.Key(id);
        return (unchecked((int)key), unchecked((int)(key >> 32)));
    }
    public static void AddTo(List<(string File, string Name, string Scenario, Action Body)> tests)
    {
        tests.Add(("SnapshotTests.cs", "identity_keys_match_native_utf16_vectors", "Empty, ASCII and surrogate-pair identities use the same frozen wire keys as the native renderer.", () =>
        {
            Check.That(ItemIdentity.Key("") == 0xCBF29CE484222325UL, "empty identity key");
            Check.That(ItemIdentity.Key(@"C:\Desk\Game.lnk") == 0xC5C232E2528E016CUL, "ASCII identity key");
            Check.That(ItemIdentity.Key("C:\\Desk\\\u00C4pfel \U0001F3AE.lnk") == 0x6087999A8E063B06UL, "UTF-16 identity key");
        }));
        tests.Add(("SnapshotTests.cs", "reordered_native_positions_keep_their_identity", "Reordered snapshot entries preserve their identities and signed monitor coordinates.", () =>
        {
            string[] ids = [@"C:\Desk\App.lnk", @"C:\Desk\Game.lnk"];
            (int X, int Y)[] points = [Packed(ids[1]), (-1800, -100), Packed(ids[0]), (3000, 900)];
            var positions = ItemIdentity.MatchPositions(ids, 2, points);
            Check.That(positions is not null && positions[ids[1]] == (-1800, -100) && positions[ids[0]] == (3000, 900), "positions followed indexes instead of identities");
        }));
        tests.Add(("SnapshotTests.cs", "changed_or_incomplete_snapshots_require_enumeration", "Truncation, unknown or repeated keys, changed item counts and invalid counts cannot reuse old metadata.", () =>
        {
            string[] ids = [@"C:\Desk\App.lnk", @"C:\Desk\Game.lnk"];
            (int X, int Y)[] valid = [Packed(ids[0]), (1, 2), Packed(ids[1]), (3, 4)];
            Check.That(ItemIdentity.MatchPositions(ids, 2, valid[..3]) is null, "truncated snapshot accepted");
            Check.That(ItemIdentity.MatchPositions(ids, 2, [Packed("unknown"), (1, 2), Packed(ids[1]), (3, 4)]) is null, "unknown key accepted");
            Check.That(ItemIdentity.MatchPositions(ids, 2, [Packed(ids[0]), (1, 2), Packed(ids[0]), (3, 4)]) is null, "duplicate key accepted");
            Check.That(ItemIdentity.MatchPositions(ids, 1, valid[..2]) is null, "removed item retained stale metadata");
            Check.That(ItemIdentity.MatchPositions(ids, int.MaxValue, valid) is null && ItemIdentity.MatchPositions(ids, -1, valid) is null, "invalid count accepted");
        }));
    }
}
