namespace MahjongXiv.Engine.Akagi;

public enum MoveKind
{
    Discard,
    Riichi,
    Pon,
    Chi,
    Kan,
    Pass,
    Ron,
    Tsumo,
}

/// <summary>One ranked candidate move with the engine's confidence (0..1, sums to ~1 across a list).</summary>
/// <param name="Tile">The tile involved (discard, or the called tile); -1 for Pass/Ron/Tsumo.</param>
/// <param name="Detail">Extra info, e.g. which chi shape.</param>
public readonly record struct MoveOption(MoveKind Kind, int Tile, double Probability, string? Detail = null, int RunStart = -1);

/// <summary>Which call buttons the popup offers, so only those moves are ranked.</summary>
public sealed record CallInput
{
    public required int[] Counts13 { get; init; }
    public IReadOnlyList<Meld> Melds { get; init; } = Array.Empty<Meld>();
    public required int Tile { get; init; }
    public required EvalContext Context { get; init; }
    public bool OpponentRiichi { get; init; }
    public TableContext? Table { get; init; }
    public bool CanPon { get; init; }
    public bool CanChi { get; init; }
    public bool CanKan { get; init; }
    public bool CanRon { get; init; }
}

/// <summary>Everything an engine needs to judge whether to pon the tile just discarded.</summary>
public sealed record PonInput
{
    public required int[] Counts13 { get; init; }
    public IReadOnlyList<Meld> Melds { get; init; } = Array.Empty<Meld>();
    public required int Tile { get; init; }
    public required EvalContext Context { get; init; }
    public bool OpponentRiichi { get; init; }
    public TableContext? Table { get; init; }
}

/// <summary>
/// The pluggable brain behind Suggest and Auto-play: picks the discard/riichi on our turn and the
/// pon on a call popup. The heuristic engine is the original MahjongXIV policy; the Akagi engine
/// blends the Akagi neural net with the Doman yaku/han value.
/// </summary>
public interface IDecisionEngine
{
    string Name { get; }

    TurnDecision DecideTurn(TurnInput input);

    bool ShouldPon(PonInput input);

    /// <summary>Rank the moves offered by a call popup (Pon / Chi / Kan / Pass / Ron), best first. Display only; no input is sent.</summary>
    IReadOnlyList<MoveOption> SuggestCall(CallInput input);
}

/// <summary>The original MahjongXIV hand-written policy, as an <see cref="IDecisionEngine"/>.</summary>
public sealed class HeuristicEngine : IDecisionEngine
{
    public string Name => "Heuristic";

    public TurnDecision DecideTurn(TurnInput input) => TurnPolicy.Decide(input);

    public bool ShouldPon(PonInput input)
        => CallPolicy.ShouldPon(input.Counts13, input.Melds, input.Tile, input.Context, input.OpponentRiichi);

    public IReadOnlyList<MoveOption> SuggestCall(CallInput input)
    {
        if (input.CanRon)
            return new[] { new MoveOption(MoveKind.Ron, -1, 1.0) };

        bool pon = input.CanPon && CallPolicy.ShouldPon(input.Counts13, input.Melds, input.Tile, input.Context, input.OpponentRiichi);
        return pon
            ? new[] { new MoveOption(MoveKind.Pon, input.Tile, 1.0), new MoveOption(MoveKind.Pass, -1, 0.0) }
            : new[] { new MoveOption(MoveKind.Pass, -1, 1.0) };
    }
}
