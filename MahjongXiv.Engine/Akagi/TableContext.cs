namespace MahjongXiv.Engine.Akagi;

/// <summary>
/// Whole-table facts the Akagi network sees beyond our own hand. Seats are relative: index 0 is us,
/// then the seats in turn order after us (1 = acts right after us).
/// </summary>
public sealed record TableContext
{
    /// <summary>Four rivers (tile34 in discard order), index 0 = us.</summary>
    public required IReadOnlyList<IReadOnlyList<int>> Rivers { get; init; }

    /// <summary>Called-meld tiles per seat when known. Null or short lists are treated as empty for that seat.</summary>
    public IReadOnlyList<IReadOnlyList<int>>? MeldTiles { get; init; }

    public IReadOnlyList<int> Scores { get; init; } = new[] { 25000, 25000, 25000, 25000 };

    public IReadOnlyList<bool> Riichi { get; init; } = new[] { false, false, false, false };

    public int Honba { get; init; }
    public int RiichiSticks { get; init; }

    /// <summary>Hand index within the game (East 1 = 0 ... South 4 = 7). Defaults to the round wind's first hand.</summary>
    public int? Kyoku { get; init; }
}
