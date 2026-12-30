namespace MahjongXiv.Engine.Akagi;

/// <summary>Tunable blend between the Akagi network and the Doman yaku/han value. Defaults are a starting point to A/B in the simulator.</summary>
public sealed record AkagiOptions
{
    public static readonly AkagiOptions Default = new();

    /// <summary>Weight on ln(network probability). 0 = ignore the network (pure yaku/han value ranking).</summary>
    public double NetWeight { get; init; } = 1.0;

    /// <summary>
    /// Weight on the within-tier value gap (V - Vbest) / Vbest, in [-1, 0]. 3.0 means a discard worth half
    /// the best one's points must be ~4.5x likelier in the network to still win.
    /// </summary>
    public double ValueWeight { get; init; } = 3.0;

    /// <summary>Log-penalty per shanten above the best, so the network can only pick a slower discard (e.g. for safety) when it is very sure.</summary>
    public double ShantenPenalty { get; init; } = 2.5;

    /// <summary>Extra penalty on a tenpai discard whose every wait is yakuless: it can never win.</summary>
    public double YakulessPenalty { get; init; } = 6.0;

    /// <summary>Weight on normalized danger against riichi players (0 safe .. 1 most dangerous tile).</summary>
    public double DangerWeight { get; init; } = 1.5;

    /// <summary>Minimum network probability of pon (vs pass) to take a pon, given a live yaku path.</summary>
    public double PonThreshold { get; init; } = 0.5;
}

/// <summary>
/// Decision engine that lets the Akagi network propose and the Doman scoring dispose: the network's
/// action probabilities are blended with exact yaku/han tenpai value (<see cref="DiscardEvaluator"/>),
/// a yakuless-wait veto and riichi-danger, because the network was trained on Tenhou fu scoring and
/// knows nothing of Doman's flat han table. Falls back to <see cref="HeuristicEngine"/> whenever the
/// network gives no answer.
/// </summary>
public sealed class AkagiEngine(IAkagiScorer scorer, AkagiOptions? options = null, IDecisionEngine? fallback = null) : IDecisionEngine
{
    private const double MinProb = 1e-4;
    private readonly AkagiOptions opt = options ?? AkagiOptions.Default;
    private readonly IDecisionEngine fallback = fallback ?? new HeuristicEngine();

    public string Name => "Akagi + Doman yaku";

    public string? LastNote { get; private set; }

    public TurnDecision DecideTurn(TurnInput input)
    {
        List<ScoredDiscard> ranked = DiscardEvaluator.Rank(input.Counts14, input.Melds, input.Seen, input.Context, input.Options);
        if (ranked.Count == 0)
            return new TurnDecision(-1, false, "no legal discard");

        int bestShanten = ranked[0].Option.Shanten;
        bool riichiPossible = input.RiichiAvailable && input.Context.Closed
                              && ranked.Any(r => r.Option.Shanten == 0 && r.Option.UkeireCount > 0);

        var legal = new List<int>(ranked.Count + 1);
        foreach (ScoredDiscard r in ranked)
            legal.Add(AkagiAction.Discard(r.Option.Tile));
        if (riichiPossible)
            legal.Add(AkagiAction.Riichi);

        string request = SnapshotBuilder.Build(
            input.Counts14, input.Melds, input.Context, input.Table, input.DrawnTile, -1, legal);
        IReadOnlyDictionary<int, double>? probs = scorer.Eval(request);
        if (probs is null)
        {
            LastNote = "Akagi unavailable; heuristic fallback";
            return fallback.DecideTurn(input);
        }

        // Discard scores: blend network log-prob, within-tier value gap, shanten tier and danger.
        long[] tierBest = new long[8];
        foreach (ScoredDiscard r in ranked)
        {
            int tier = Math.Min(7, r.Option.Shanten);
            tierBest[tier] = Math.Max(tierBest[tier], r.Value);
        }

        int[] seen = input.Seen ?? input.Counts14;
        bool threatened = input.ThreatRivers.Count > 0;
        int maxDanger = 1;
        var danger = new Dictionary<int, int>();
        if (threatened)
        {
            foreach (ScoredDiscard r in ranked)
            {
                int d = DangerCalculator.Danger(r.Option.Tile, input.ThreatRivers, seen);
                danger[r.Option.Tile] = d;
                maxDanger = Math.Max(maxDanger, d);
            }
        }

        var scores = new (ScoredDiscard Discard, double Score)[ranked.Count];
        for (int i = 0; i < ranked.Count; i++)
        {
            ScoredDiscard r = ranked[i];
            int tile = r.Option.Tile;
            int tier = Math.Min(7, r.Option.Shanten);
            double p = Math.Max(MinProb, probs.GetValueOrDefault(AkagiAction.Discard(tile)));

            double score = opt.NetWeight * Math.Log(p);
            score += opt.ValueWeight * (r.Value - tierBest[tier]) / Math.Max(1.0, tierBest[tier]);
            score -= opt.ShantenPenalty * (r.Option.Shanten - bestShanten);
            if (r.Option.Shanten == 0 && r.Value == 0)
                score -= opt.YakulessPenalty;
            if (threatened)
                score -= opt.DangerWeight * danger[tile] / maxDanger;
            scores[i] = (r, score);
        }

        // Softmax over the blended scores = how confident we are in each discard.
        double maxScore = scores.Max(x => x.Score);
        double sum = scores.Sum(x => Math.Exp(x.Score - maxScore));
        var discardOptions = scores
            .OrderByDescending(x => x.Score)
            .Select(x => new MoveOption(MoveKind.Discard, x.Discard.Option.Tile, Math.Exp(x.Score - maxScore) / sum))
            .ToList();
        ScoredDiscard best = scores.OrderByDescending(x => x.Score).First().Discard;

        // Riichi: the network asks for it, or the hand cannot win without it (every wait yakuless when dama).
        if (riichiPossible)
        {
            double pRiichi = probs.GetValueOrDefault(AkagiAction.Riichi);
            double pBestDiscard = ranked.Max(r => probs.GetValueOrDefault(AkagiAction.Discard(r.Option.Tile)));
            bool needsRiichi = !HasDamaYaku(input, ranked);
            if (pRiichi >= pBestDiscard || needsRiichi)
            {
                DiscardOption pick = PickRiichiDiscard(ranked, input);
                string why = needsRiichi && pRiichi < pBestDiscard ? "riichi (no yaku without it)" : $"riichi (net {pRiichi:P0})";
                double pr = needsRiichi ? 0.99 : pRiichi / Math.Max(MinProb, pRiichi + pBestDiscard);
                var withRiichi = new List<MoveOption> { new(MoveKind.Riichi, pick.Tile, pr, why) };
                withRiichi.AddRange(discardOptions.Select(o => o with { Probability = o.Probability * (1 - pr) }));
                LastNote = why;
                return new TurnDecision(pick.Tile, true, $"akagi: {why}", withRiichi);
            }
        }

        LastNote = $"net {probs.GetValueOrDefault(AkagiAction.Discard(best.Option.Tile)):P0}, value {best.Value}";
        return new TurnDecision(best.Option.Tile, false, $"akagi: {LastNote}", discardOptions);
    }

    public bool ShouldPon(PonInput input)
    {
        if (input.Tile < 0 || input.Counts13[input.Tile] < 2 || input.OpponentRiichi)
            return false;

        // An open hand that can never win is worthless, whatever the network thinks.
        if (!CallPolicy.YakuPathAlive(input.Counts13, input.Melds, input.Tile, input.Context))
            return false;

        string request = SnapshotBuilder.Build(
            input.Counts13, input.Melds, input.Context, input.Table, -1, input.Tile,
            new[] { AkagiAction.Pon, AkagiAction.Pass });
        IReadOnlyDictionary<int, double>? probs = scorer.Eval(request);
        if (probs is null)
            return fallback.ShouldPon(input);

        double pPon = probs.GetValueOrDefault(AkagiAction.Pon);
        LastNote = $"pon {pPon:P0}";
        return pPon >= opt.PonThreshold;
    }

    public IReadOnlyList<MoveOption> SuggestCall(CallInput input)
    {
        if (input.CanRon)
            return new[] { new MoveOption(MoveKind.Ron, -1, 1.0) };

        var legal = new List<int> { AkagiAction.Pass };
        var chiShapes = new List<(int Id, int Low, string Name)>();
        if (input.CanPon && input.Tile >= 0 && input.Counts13[input.Tile] >= 2)
            legal.Add(AkagiAction.Pon);
        if (input.CanKan && input.Tile >= 0 && input.Counts13[input.Tile] >= 3)
            legal.Add(AkagiAction.Kan(input.Tile));
        if (input.CanChi && Tiles.IsNumber(input.Tile))
        {
            int rank = Tiles.Rank(input.Tile);
            int t = input.Tile;
            // tile is the lowest / middle / highest of the run
            if (rank <= 7 && input.Counts13[t + 1] > 0 && input.Counts13[t + 2] > 0)
                chiShapes.Add((AkagiAction.ChiLow, t, $"{Tiles.Name(t)}{Tiles.Name(t + 1)}{Tiles.Name(t + 2)}"));
            if (rank >= 2 && rank <= 8 && input.Counts13[t - 1] > 0 && input.Counts13[t + 1] > 0)
                chiShapes.Add((AkagiAction.ChiMid, t - 1, $"{Tiles.Name(t - 1)}{Tiles.Name(t)}{Tiles.Name(t + 1)}"));
            if (rank >= 3 && input.Counts13[t - 1] > 0 && input.Counts13[t - 2] > 0)
                chiShapes.Add((AkagiAction.ChiHigh, t - 2, $"{Tiles.Name(t - 2)}{Tiles.Name(t - 1)}{Tiles.Name(t)}"));
            foreach ((int id, _, _) in chiShapes)
                legal.Add(id);
        }

        string request = SnapshotBuilder.Build(input.Counts13, input.Melds, input.Context, input.Table, -1, input.Tile, legal);
        IReadOnlyDictionary<int, double>? probs = scorer.Eval(request);
        if (probs is null)
        {
            return fallback.SuggestCall(input);
        }

        // An open hand that can never win is worthless, whatever the network thinks: crush those moves.
        bool yakuAlive = input.Tile >= 0 && CallPolicy.YakuPathAlive(input.Counts13, input.Melds, input.Tile, input.Context);
        var raw = new List<MoveOption>();
        foreach (int id in legal)
        {
            double p = probs.GetValueOrDefault(id);
            if (id != AkagiAction.Pass && (!yakuAlive || input.OpponentRiichi))
                p *= 0.02;

            if (id == AkagiAction.Pass)
                raw.Add(new MoveOption(MoveKind.Pass, -1, p));
            else if (id == AkagiAction.Pon)
                raw.Add(new MoveOption(MoveKind.Pon, input.Tile, p));
            else if (id >= 42 && id <= 75)
                raw.Add(new MoveOption(MoveKind.Kan, input.Tile, p));
            else
            {
                var shape = chiShapes.First(c => c.Id == id);
                raw.Add(new MoveOption(MoveKind.Chi, input.Tile, p, shape.Name, shape.Item2));
            }
        }

        double total = raw.Sum(o => o.Probability);
        return raw.OrderByDescending(o => o.Probability)
                  .Select(o => o with { Probability = total > 0 ? o.Probability / total : 0 })
                  .ToList();
    }

    /// <summary>Whether the best tenpai discards have at least one winnable wait without declaring riichi.</summary>
    private static bool HasDamaYaku(TurnInput input, List<ScoredDiscard> ranked)
    {
        Span<int> hand13 = stackalloc int[Tiles.TypeCount];
        Span<int> hand14 = stackalloc int[Tiles.TypeCount];
        foreach (ScoredDiscard r in ranked)
        {
            if (r.Option.Shanten != 0)
                continue;
            input.Counts14.CopyTo(hand13);
            hand13[r.Option.Tile]--;
            foreach (AcceptTile accept in r.Option.Accepts)
            {
                hand13.CopyTo(hand14);
                hand14[accept.Tile]++;
                var winCtx = new WinContext
                {
                    WinTile = accept.Tile,
                    Riichi = false,
                    SeatWind = input.Context.SeatWind,
                    RoundWind = input.Context.RoundWind,
                    DoraIndicators = input.Context.DoraIndicators,
                };
                WinResult? res = YakuCalculator.Evaluate(hand14, input.Melds, winCtx);
                if (res is { HasYaku: true })
                    return true;
            }
        }

        return false;
    }

    /// <summary>Highest exact-value tenpai discard, dodging furiten (a wait already in our river).</summary>
    private static DiscardOption PickRiichiDiscard(List<ScoredDiscard> ranked, TurnInput input)
    {
        DiscardOption? fallbackPick = null;
        foreach (ScoredDiscard r in ranked)
        {
            if (r.Option.Shanten != 0)
                break; // ranked is sorted by shanten first
            fallbackPick ??= r.Option;
            bool furiten = r.Option.Accepts.Any(a => input.OwnRiver.Contains(a.Tile));
            if (!furiten)
                return r.Option;
        }

        return fallbackPick ?? ranked[0].Option;
    }
}
