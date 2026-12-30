using MahjongXiv.Core.Game;

namespace MahjongXiv.Core;

/// <summary>
/// Learns the newest discard of each opponent from the rivers. It does not assume the river nodes are in
/// discard order: the new tile is the one whose count went up since the last read, so it also works if the
/// reader returns tiles in a different order. Calls shrink a river (the called tile is taken); that is ignored.
/// </summary>
internal sealed class DiscardTracker
{
    private readonly int[][] prevCounts = new int[4][];
    private readonly int[] prevLen = new int[4];
    private bool seeded;

    /// <summary>The most recent discard by any opponent, or -1 before one has been seen.</summary>
    public int LastDiscard { get; private set; } = -1;

    /// <summary>Newest discard per seat (index 0 = us, unused), or -1.</summary>
    public int[] NewestBySeat { get; } = [-1, -1, -1, -1];

    public void Reset()
    {
        seeded = false;
        LastDiscard = -1;
        Array.Fill(NewestBySeat, -1);
        Array.Clear(prevLen);
    }

    /// <summary>Feed the latest board read. Returns true if an opponent's river grew.</summary>
    public bool Update(BoardSnapshot? board)
    {
        if (board is null)
            return false;

        bool grew = false;
        for (int seat = 0; seat < 4 && seat < board.Rivers.Count; seat++)
        {
            IReadOnlyList<int> river = board.Rivers[seat];
            int[] counts = new int[Engine.Tiles.TypeCount];
            foreach (int t in river)
                counts[t]++;

            if (seeded && seat != MjConstants.SelfIndex && river.Count > prevLen[seat] && prevCounts[seat] is { } before)
            {
                int newest = -1;
                for (int t = 0; t < counts.Length; t++)
                    if (counts[t] > before[t])
                        newest = t;

                // Several tiles at once (missed a poll): prefer the one nearest the end of the river.
                for (int i = river.Count - 1; i >= 0; i--)
                    if (counts[river[i]] > before[river[i]])
                    {
                        newest = river[i];
                        break;
                    }

                if (newest >= 0)
                {
                    NewestBySeat[seat] = newest;
                    LastDiscard = newest;
                    grew = true;
                }
            }

            prevCounts[seat] = counts;
            prevLen[seat] = river.Count;
        }

        seeded = true;
        return grew;
    }
}
