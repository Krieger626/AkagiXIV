using MahjongXiv.Core.Game;

namespace MahjongXiv.Core;

/// <summary>
/// Our concealed hand while we are waiting (a call popup is up, an opponent is acting). The live read is unreliable then:
/// during a call popup the game shows 14 tiles, one extra in slot 13. So the waiting hand is derived instead: the last
/// hand read on our own turn (14 tiles, reliable) minus the tile we then discarded, which shows up as our own river
/// growing by one. Falls back to the live read when it is exactly 13 tiles, and to a recent clean read as a last resort.
/// Shared by the suggestion UI and auto-play so both judge calls against the same hand.
/// </summary>
internal static class WaitingHand
{
    private static HandSnapshot turnHand;
    private static bool hasTurn;
    private static int turnOwnLen = -1;
    private static HandSnapshot derived;
    private static bool hasDerived;

    private static int[]? prevOwn;
    private static int prevOwnLen = -1;

    // Own calls this hand. The game leaves stale tile textures in hand slots after a call, so the number of calls is
    // counted here (entering state 28 = the discard after a call) and the hand reader trims to the real tile count.
    private static int prevState = -1;
    private static int lastCallOwnLen = -1;
    private static bool pendingMeldInfer;
    private static readonly List<Engine.Meld> trackedMelds = new();
    private static int lastOffer = -1;
    private static int[]? preCallCounts;

    /// <summary>Calls we have made this hand (Pon/Chi/Kan), counted from the game's post-call state.</summary>
    public static int OwnCalls { get; private set; }

    /// <summary>Melds of ours worked out from the hand before and after a call (may be fewer than <see cref="OwnCalls"/>).</summary>
    public static IReadOnlyList<Engine.Meld> TrackedMelds => trackedMelds;

    public static void Reset()
    {
        hasTurn = hasDerived = false;
        turnOwnLen = prevOwnLen = -1;
        prevOwn = null;
        OwnCalls = 0;
        prevState = -1;
        lastCallOwnLen = -1;
        pendingMeldInfer = false;
        trackedMelds.Clear();
        lastOffer = -1;
        preCallCounts = null;
    }

    /// <summary>A call popup offered <paramref name="tile"/> while our waiting hand was <paramref name="waiting"/>.</summary>
    public static void NoteOffer(int tile, in HandSnapshot waiting)
    {
        lastOffer = tile;
        preCallCounts = waiting.Counts is null ? null : (int[])waiting.Counts.Clone();
    }

    /// <summary>Feed the latest reads. Safe to call from several places each frame.</summary>
    public static void Update(int state, in HandSnapshot live, bool liveRead, BoardSnapshot? board)
    {
        if (state == 2)
        {
            Reset(); // new hand dealt: anything remembered belongs to the previous hand
            return;
        }

        int ownLen = board is { Rivers.Count: > 0 } ? board.Rivers[MjConstants.SelfIndex].Count : -1;

        // Entering state 28 after we have discarded since the last call = a new call of ours.
        if (state == 28 && prevState != 28 && ownLen >= 0 && ownLen > lastCallOwnLen)
        {
            OwnCalls++;
            lastCallOwnLen = ownLen;
            pendingMeldInfer = true;
            MjLog.Info($"own call #{OwnCalls} detected (offered tile {(lastOffer >= 0 ? Engine.Tiles.Name(lastOffer) : "unknown")}).");
        }

        prevState = state;
        if (pendingMeldInfer && state == 28 && live.SlotTiles is not null)
            InferMeld(live);

        // Our own newest discard: the tile whose count went up in our river.
        int ownNewest = -1;
        if (board is { Rivers.Count: > 0 })
        {
            int[] counts = new int[Engine.Tiles.TypeCount];
            foreach (int t in board.Rivers[MjConstants.SelfIndex])
                counts[t]++;
            if (prevOwn is not null && ownLen > prevOwnLen)
                for (int t = 0; t < counts.Length; t++)
                    if (counts[t] > prevOwn[t])
                        ownNewest = t;
            prevOwn = counts;
            prevOwnLen = ownLen;
        }

        // Our own turn (6/30) or the discard after a call (28): the 14-tile read is the real hand.
        if (liveRead && state is 6 or 30 or 28 && live.TilesRead == 14 - 3 * live.MeldCount)
        {
            turnHand = live;
            hasTurn = true;
            turnOwnLen = ownLen;
            hasDerived = false;
            return;
        }

        if (hasTurn && !hasDerived && ownNewest >= 0 && ownLen == turnOwnLen + 1 && turnHand.Counts[ownNewest] > 0)
        {
            int[] counts = (int[])turnHand.Counts.Clone();
            int[] aka = (int[])turnHand.AkaByType.Clone();
            counts[ownNewest]--;
            if (aka[ownNewest] > counts[ownNewest])
                aka[ownNewest] = counts[ownNewest]; // the plain copy goes first, so a red five only leaves if it was the only one
            derived = new HandSnapshot(counts, aka, counts.Sum(), EmjBoardReader.ToNotation(counts),
                turnHand.SlotTiles, turnHand.SlotIcons, turnHand.Melds, turnHand.VisibleNodes);
            hasDerived = true;
        }
    }

    /// <summary>
    /// Work out the meld just made: hand before the call minus the real hand after it (the first slots, left to right)
    /// is what went into the meld, plus the offered tile.
    /// </summary>
    private static void InferMeld(in HandSnapshot live)
    {
        pendingMeldInfer = false;
        int n = 14 - 3 * OwnCalls;
        if (preCallCounts is null || lastOffer < 0 || n <= 0 || n > 13)
            return;

        var post = new int[Engine.Tiles.TypeCount];
        for (int i = 0; i < n && i < live.SlotTiles.Length; i++)
            if (live.SlotTiles[i] is >= 0 and < Engine.Tiles.TypeCount)
                post[live.SlotTiles[i]]++;

        var tiles = new List<int> { lastOffer };
        bool ok = true;
        for (int t = 0; t < post.Length; t++)
        {
            int removed = preCallCounts[t] - post[t];
            if (removed < 0) { ok = false; break; }
            for (int k = 0; k < removed; k++)
                tiles.Add(t);
        }

        if (ok && Engine.Meld.TryClassify(tiles, out Engine.Meld meld))
        {
            trackedMelds.Add(meld);
            MjLog.Info($"own meld inferred: {meld.Kind} {string.Join("", meld.Tiles.Select(Engine.Tiles.Name))} (hand before '{EmjBoardReader.ToNotation(preCallCounts)}').");
        }
        else if (preCallCounts[lastOffer] >= 2)
        {
            trackedMelds.Add(new Engine.Meld(Engine.MeldKind.Pon, new[] { lastOffer, lastOffer, lastOffer }));
            MjLog.Warn($"own meld: slots did not match the hand before the call; assuming Pon of {Engine.Tiles.Name(lastOffer)}.");
        }
        else
        {
            MjLog.Warn("own meld: could not work out the called set.");
        }
    }

    /// <summary>The best available waiting hand, and where it came from (for the log and the UI).</summary>
    public static bool TryGet(in HandSnapshot live, out HandSnapshot hand, out string source)
    {
        if (live.Counts is not null && live.TilesRead == 13 - 3 * live.MeldCount)
        {
            hand = live;
            source = "live";
            return true;
        }

        // During a popup the game shows 14 tiles; slot 13 holds the extra one. Live minus slot 13 is the real hand
        // (matched the turn-derived hand in every logged popup), and works even before our first turn of a hand.
        if (live.Counts is not null && live.TilesRead == 14 - 3 * live.MeldCount
            && live.SlotTiles is { Length: > 13 } && live.SlotTiles[13] is >= 0 and < Engine.Tiles.TypeCount
            && live.Counts[live.SlotTiles[13]] > 0)
        {
            int t = live.SlotTiles[13];
            int[] counts = (int[])live.Counts.Clone();
            int[] aka = (int[])live.AkaByType.Clone();
            counts[t]--;
            if (aka[t] > counts[t])
                aka[t] = counts[t];
            hand = new HandSnapshot(counts, aka, counts.Sum(), EmjBoardReader.ToNotation(counts),
                live.SlotTiles, live.SlotIcons, live.Melds, live.VisibleNodes);
            source = "live minus slot 13";
            return true;
        }

        if (hasDerived)
        {
            hand = derived;
            source = "derived from last turn";
            return true;
        }

        if (EmjBoardReader.TryGetLastGoodWaitingHand(out hand))
        {
            source = "remembered";
            return true;
        }

        hand = default;
        source = "none";
        return false;
    }
}
