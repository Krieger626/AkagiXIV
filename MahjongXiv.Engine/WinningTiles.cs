namespace MahjongXiv.Engine;

/// <summary>One winning tile of a tenpai hand.</summary>
/// <param name="Left">Copies not yet visible anywhere (our hand, rivers, melds, dora indicators).</param>
/// <param name="Probability">Chance the next unseen tile is this one (0..1); 0 when the win would have no yaku.</param>
/// <param name="HasYaku">Whether winning on this tile would actually pay (an open hand with no yaku cannot win).</param>
public readonly record struct WinningTile(int Tile, int Left, double Probability, bool HasYaku);

/// <summary>The winning tiles of a hand (or of the hand after a planned discard).</summary>
/// <param name="Tiles">Winning tiles, most copies left first.</param>
/// <param name="TotalLeft">Copies left across the tiles that can actually win.</param>
/// <param name="TotalProbability">Chance the next unseen tile completes the hand (sum over winnable tiles).</param>
/// <param name="Unseen">Tiles not visible to us: the live wall plus opponents' concealed tiles.</param>
/// <param name="AfterDiscard">The discard this assumes (14-tile hand), or -1 when reading the hand as is.</param>
/// <param name="Shanten">0 when tenpai; otherwise Tiles is empty.</param>
public sealed record WinningTilesReport(
    IReadOnlyList<WinningTile> Tiles, int TotalLeft, double TotalProbability, int Unseen, int AfterDiscard, int Shanten);

/// <summary>Winning-tile summary shown in the suggestion UI: which tiles win, how many are left, and how likely a hit is.</summary>
public static class WinningTiles
{
    private const int WallAndHands = 136;

    /// <param name="counts">Concealed tiles: 13 (read as is) or 14 (then <paramref name="discard"/> is removed first).</param>
    /// <param name="discard">The planned discard for a 14-tile hand, or -1.</param>
    /// <param name="seen">Copies visible across the table (cap 4 per type); null = our own tiles only.</param>
    public static WinningTilesReport Compute(
        int[] counts, int discard, IReadOnlyList<Meld> melds, int[]? seen, EvalContext ctx)
    {
        var hand = (int[])counts.Clone();
        if (discard >= 0 && hand[discard] > 0)
            hand[discard]--;

        int[] visible = seen ?? (int[])counts.Clone();
        int unseen = Math.Max(1, WallAndHands - visible.Sum());

        int shanten = ShantenCalculator.Calculate(hand, melds.Count);
        if (shanten != 0)
            return new WinningTilesReport(Array.Empty<WinningTile>(), 0, 0, unseen, discard, shanten);

        var winning = new List<WinningTile>();
        var work = (int[])hand.Clone();
        for (int t = 0; t < Tiles.TypeCount; t++)
        {
            if (work[t] >= 4)
                continue;

            work[t]++;
            bool complete = ShantenCalculator.Calculate(work, melds.Count) == ShantenCalculator.Complete;
            WinResult? result = complete ? YakuCalculator.Evaluate(work, melds, WinCtx(t, ctx)) : null;
            work[t]--;

            if (!complete)
                continue;

            int left = Math.Max(0, 4 - visible[t]);
            bool hasYaku = result is { HasYaku: true };
            winning.Add(new WinningTile(t, left, hasYaku ? (double)left / unseen : 0.0, hasYaku));
        }

        winning.Sort((a, b) => b.Left.CompareTo(a.Left));
        int totalLeft = winning.Where(w => w.HasYaku).Sum(w => w.Left);
        double totalProb = winning.Sum(w => w.Probability);
        return new WinningTilesReport(winning, totalLeft, totalProb, unseen, discard, 0);
    }

    // Riichi is assumed for a closed hand, matching how the discard evaluator prices tenpai: the bot declares it.
    private static WinContext WinCtx(int tile, EvalContext ctx) => new()
    {
        WinTile = tile,
        Tsumo = false,
        Riichi = ctx.Closed,
        SeatWind = ctx.SeatWind,
        RoundWind = ctx.RoundWind,
        AkaCount = ctx.AkaByType?.Sum() ?? 0,
        DoraIndicators = ctx.DoraIndicators,
    };
}
