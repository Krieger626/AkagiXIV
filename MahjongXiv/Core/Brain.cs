using MahjongXiv.Core.Game;
using MahjongXiv.Engine;
using MahjongXiv.Engine.Akagi;

namespace MahjongXiv.Core;

/// <summary>
/// Owns the decision engine shared by Suggest mode and Auto-play. Starts the Akagi helper lazily; if it
/// is missing or keeps failing, everything quietly falls back to the heuristic engine.
/// </summary>
internal sealed class Brain : IDisposable
{
    private readonly HeuristicEngine heuristic = new();
    private AkagiBotClient? client;
    private AkagiEngine? akagi;
    private bool akagiTried;

    /// <summary>Why Akagi is not active (null when it is, or when it was not requested).</summary>
    public string? AkagiProblem { get; private set; }

    public IDecisionEngine Current
    {
        get
        {
            if (Plugin.Cfg.Engine == EngineKind.Akagi && TryAkagi() is { } engine)
                return engine;
            return heuristic;
        }
    }

    public string Status => Current.Name + (AkagiProblem is { } p && Plugin.Cfg.Engine == EngineKind.Akagi ? $" (Akagi off: {p})" : string.Empty);

    private AkagiEngine? TryAkagi()
    {
        if (akagi is not null)
        {
            if (client is { IsAlive: false, LastError: not null } c && akagiTried)
                AkagiProblem = c.LastError;
            return akagi;
        }

        if (akagiTried)
            return null;
        akagiTried = true;

        string? dir = Plugin.PluginInterface.AssemblyLocation.DirectoryName;
        string? exe = AkagiBotClient.FindExecutable(dir);
        if (exe is null)
        {
            AkagiProblem = "akagi_stdio.exe not found next to the plugin";
            MjLog.Warn("Akagi helper not found; using the heuristic engine.");
            return null;
        }

        client = new AkagiBotClient(exe);
        akagi = new AkagiEngine(client);
        MjLog.Info($"Akagi engine ready ({exe}).");
        return akagi;
    }

    public void Dispose() => client?.Dispose();

    // ---- table -> engine input ------------------------------------------------

    public static EvalContext BuildEvalContext(in HandSnapshot snap, BoardSnapshot? board)
    {
        int seatWind = board?.Panels[MjConstants.SelfIndex].Wind switch
        {
            "South" => 1,
            "West" => 2,
            "North" => 3,
            _ => 0,
        };

        return new EvalContext
        {
            SeatWind = seatWind,
            RoundWind = 0, // not readable yet; East is right for quick matches
            Dealer = seatWind == 0,
            Closed = snap.MeldCount == 0,
            DoraIndicators = board?.DoraIndicators,
            AkaByType = snap.AkaByType,
        };
    }

    /// <summary>Whole-table facts for the network. Seat order of the opponent rivers follows the reader's node order (see BoardSnapshot).</summary>
    public static TableContext? BuildTable(BoardSnapshot? board)
    {
        if (board is null || board.Rivers.Count < 4 || board.Panels.Count < 4)
            return null;

        return new TableContext
        {
            Rivers = board.Rivers,
            Scores = board.Panels.Select(p => p.Score).ToArray(),
            Riichi = board.Panels.Select(p => p.Riichi).ToArray(),
        };
    }

    public static TurnInput BuildTurn(in HandSnapshot snap, BoardSnapshot? board, bool riichiAvailable)
        => new()
        {
            Counts14 = snap.Counts,
            Melds = snap.Melds,
            Seen = board?.BuildSeen(snap.Counts, snap.Melds),
            Context = BuildEvalContext(snap, board),
            ThreatRivers = (IReadOnlyList<IReadOnlyList<int>>?)board?.ThreatRivers ?? Array.Empty<IReadOnlyList<int>>(),
            OwnRiver = board?.OwnRiver ?? Array.Empty<int>(),
            RiichiAvailable = riichiAvailable,
            Table = BuildTable(board),
            DrawnTile = snap.SlotTiles.Length > 13 ? snap.SlotTiles[13] : -1,
        };

    public static CallInput BuildCall(in HandSnapshot snap, BoardSnapshot? board, int tile, IReadOnlyList<ActionOption> options)
    {
        bool Has(string label) => options.Any(o => o.Label.Contains(label, StringComparison.OrdinalIgnoreCase));
        return new CallInput
        {
            Counts13 = snap.Counts,
            Melds = snap.Melds,
            Tile = tile,
            Context = BuildEvalContext(snap, board),
            OpponentRiichi = board?.AnyOpponentRiichi ?? false,
            Table = BuildTable(board),
            CanPon = Has("Pon"),
            CanChi = Has("Chi") || Has("Chii"),
            CanKan = Has("Kan"),
            CanRon = Has("Ron"),
        };
    }

    public static PonInput BuildPon(in HandSnapshot snap, BoardSnapshot? board, int tile)
        => new()
        {
            Counts13 = snap.Counts,
            Melds = snap.Melds,
            Tile = tile,
            Context = BuildEvalContext(snap, board),
            OpponentRiichi = board?.AnyOpponentRiichi ?? false,
            Table = BuildTable(board),
        };
}
