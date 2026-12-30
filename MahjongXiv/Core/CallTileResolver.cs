using MahjongXiv.Core.Game;

namespace MahjongXiv.Core;

/// <summary>
/// Works out which tile a call popup is offering. The popup itself does not say, so the tile is tracked
/// from river growth; that can be missed (plugin started mid-hand, a slow river update) or go stale.
/// This validates the tracked tile against the offered buttons and, if it does not fit, infers it.
/// </summary>
internal static class CallTileResolver
{
    /// <summary>
    /// A pon needs a pair of the offered tile in our hand. If the tracked tile fails that, the offered tile must be the
    /// last discard of some opponent that we hold a pair of; if exactly one such tile exists, that is it.
    /// Returns -1 when it cannot be determined safely.
    /// </summary>
    /// <summary>Every river in full, for diagnosing a tile we could not identify.</summary>
    public static string DescribeRivers(BoardSnapshot? board) =>
        board is null
            ? "no board"
            : string.Join(" / ", board.Rivers.Select((r, i) => $"s{i}({r.Count}):{string.Join(' ', r.Select(Engine.Tiles.Name))}"));

    public static int Resolve(int tracked, in HandSnapshot snap, BoardSnapshot? board, bool ponOffered, int[]? newestBySeat, out string how)
    {
        if (tracked >= 0 && (!ponOffered || snap.Counts[tracked] >= 2))
        {
            how = "tracked";
            return tracked;
        }

        if (ponOffered && board is not null)
        {
            var candidates = new HashSet<int>();
            for (int i = 0; i < board.Rivers.Count; i++)
            {
                if (i == MjConstants.SelfIndex || board.Rivers[i].Count == 0)
                    continue;
                int last = newestBySeat is { Length: > 0 } && i < newestBySeat.Length && newestBySeat[i] >= 0
                    ? newestBySeat[i]
                    : board.Rivers[i][^1];
                if (snap.Counts[last] >= 2)
                    candidates.Add(last);
            }

            if (candidates.Count == 1)
            {
                how = tracked >= 0 ? "inferred (tracked tile did not fit)" : "inferred";
                return candidates.First();
            }
        }

        // A pon needs a pair, so if the hand holds exactly one pair-or-better tile type, that must be the offered tile.
        if (ponOffered)
        {
            int only = -1, pairTypes = 0;
            for (int t = 0; t < snap.Counts.Length; t++)
                if (snap.Counts[t] >= 2)
                {
                    pairTypes++;
                    only = t;
                }

            if (pairTypes == 1)
            {
                how = "inferred (only pair in hand)";
                return only;
            }
        }

        how = tracked >= 0 ? "tracked tile does not match the offered call" : "offered tile unknown";
        return -1;
    }
}
