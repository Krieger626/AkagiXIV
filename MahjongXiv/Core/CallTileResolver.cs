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

        how = tracked >= 0 ? "tracked tile does not match the offered call" : "offered tile unknown";
        return -1;
    }
}
