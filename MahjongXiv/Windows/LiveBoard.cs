using MahjongXiv.Core;
using MahjongXiv.Core.Game;
using MahjongXiv.Engine;
using MahjongXiv.Engine.Akagi;

namespace MahjongXiv.Windows;

internal enum BoardPhase
{
    NoMatch,
    Watching,
    OurTurn,
    CallOffered,
    BetweenHands,
}

/// <summary>
/// Throttled read of the live Doman Mahjong board, shared by the idle and running panels. Derives the
/// same decision the <see cref="AutoPlayController"/> would make so the cockpit shows what the bot is about to do.
/// </summary>
internal sealed class LiveBoard
{
    private const int CallLabelIndex = 7; // AtkValues slot holding the offered-action label in state 15
    private const int UnreadableGraceMs = 1500; // ignore transient decode gaps (deals, animations)
    private const int ReadIntervalMs = 300;
    private readonly HandAnalyzer analyzer = new();
    private string decisionKey = string.Empty;
    private TurnDecision cachedDecision;
    private string callKey = string.Empty;
    private IReadOnlyList<MoveOption> cachedCall = Array.Empty<MoveOption>();
    private readonly int[] prevRiverLens = new int[4];
    private bool riversSeeded;
    private int lastDiscardTile = -1;
    private long lastTick;
    private long unreadableSince;

    public bool Present { get; private set; }
    public int State { get; private set; } = -1;
    public BoardPhase Phase { get; private set; } = BoardPhase.NoMatch;

    public bool HandRead { get; private set; }

    /// <summary>Hand tiles are on screen but none decode to a known texture (persisted) — an incompatible tile design or a patch.</summary>
    public bool TilesUnreadable { get; private set; }
    public HandSnapshot Snapshot { get; private set; }
    public HandReport Report { get; private set; } = new();

    public bool HandComplete { get; private set; }
    public int BestDiscard { get; private set; } = -1;
    public bool RonOffered { get; private set; }

    /// <summary>The whole-table read (rivers, dora, seat panels) from the latest refresh; null when unreadable.</summary>
    public BoardSnapshot? Table { get; private set; }

    /// <summary>The tile most recently discarded by an opponent (what a call popup is offering), or -1.</summary>
    public int LastDiscard => lastDiscardTile;

    /// <summary>The ranked moves to show: discards on our turn, call options when a popup is up. Empty otherwise.</summary>
    public IReadOnlyList<MoveOption> Options { get; private set; } = Array.Empty<MoveOption>();

    /// <summary>The engine's full turn decision (discard, riichi, reason) when it is our turn; default otherwise.</summary>
    public TurnDecision Decision { get; private set; }

    public void Refresh()
    {
        long now = Environment.TickCount64;
        if (now - lastTick < ReadIntervalMs)
            return;
        lastTick = now;

        Present = AddonPresent();
        State = Present ? EmjBoardReader.ReadStateCode() : -1;
        Phase = MapPhase(Present, State);

        HandComplete = false;
        BestDiscard = -1;
        RonOffered = false;
        Decision = default;
        Options = Array.Empty<MoveOption>();
        Table = Present ? EmjBoardReader.TryReadBoard() : null;
        TrackDiscards(Table);

        HandSnapshot snap = default;
        bool read = Present && EmjBoardReader.TryReadHand(out snap);
        HandRead = read;
        Snapshot = read ? snap : default;

        bool unreadableNow = Present && !read && snap.VisibleNodes > 0;
        if (unreadableNow)
        {
            if (unreadableSince == 0)
                unreadableSince = now;
            TilesUnreadable = now - unreadableSince >= UnreadableGraceMs;
        }
        else
        {
            unreadableSince = 0;
            TilesUnreadable = false;
        }

        if (HandRead)
        {
            Report = analyzer.Analyze(Snapshot.Counts, Snapshot.MeldCount);
            if (Phase == BoardPhase.OurTurn)
            {
                HandComplete = Report.Shanten == ShantenCalculator.Complete;
                if (!HandComplete && Report.Shape == HandShape.Discard && Report.Discards.Count > 0)
                {
                    BestDiscard = Report.Discards[0].Tile;
                    Decision = DecideTurn();
                    if (Decision.Discard >= 0)
                        BestDiscard = Decision.Discard;
                    Options = Decision.Options ?? FromReport(Report);
                }
            }
        }
        else
        {
            Report = new HandReport();
        }

        if (Phase == BoardPhase.CallOffered && HandRead)
            Options = SuggestCall();

        if (Phase == BoardPhase.CallOffered)
        {
            string? label = EmjBoardReader.ReadActionLabel(CallLabelIndex);
            RonOffered = label is not null && label.Contains("Ron", StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// The engine's pick for the current 14-tile hand. Cached on the visible table (hand + rivers + engine) so the
    /// ~3 reads a second do not re-run the solver or the network while nothing has changed.
    /// </summary>
    private TurnDecision DecideTurn()
    {
        BoardSnapshot? table = Table;
        string key = $"{Plugin.Cfg.Engine}|{Snapshot.Notation}|{Snapshot.MeldCount}|{string.Join(',', table?.Rivers.Select(r => r.Count) ?? [])}|{table?.AnyOpponentRiichi}";
        if (key == decisionKey)
            return cachedDecision;

        int riichiOption = EmjBoardReader.ReadActionOptions().Any(o => o.Label.Contains("Riichi", StringComparison.OrdinalIgnoreCase)) ? 1 : -1;
        cachedDecision = Plugin.Instance.Brain.Current.DecideTurn(Brain.BuildTurn(Snapshot, table, riichiOption >= 0));
        decisionKey = key;
        return cachedDecision;
    }

    /// <summary>Fallback ranking (heuristic engine): the top discards, confidence = share of the options' acceptance.</summary>
    private static IReadOnlyList<MoveOption> FromReport(HandReport report)
    {
        var top = report.Discards.Take(3).ToList();
        double total = Math.Max(1, top.Sum(d => d.UkeireCount));
        return top.Select(d => new MoveOption(MoveKind.Discard, d.Tile, d.UkeireCount / total)).ToList();
    }

    /// <summary>Watch opponents' rivers grow to learn the tile a call popup is offering (the popup does not say).</summary>
    private void TrackDiscards(BoardSnapshot? table)
    {
        if (table is null)
            return;

        for (int i = 0; i < prevRiverLens.Length && i < table.Rivers.Count; i++)
        {
            IReadOnlyList<int> river = table.Rivers[i];
            if (riversSeeded && i != MjConstants.SelfIndex && river.Count > prevRiverLens[i])
                lastDiscardTile = river[river.Count - 1];
            prevRiverLens[i] = river.Count;
        }

        riversSeeded = true;
    }

    private IReadOnlyList<MoveOption> SuggestCall()
    {
        if (lastDiscardTile < 0 || Snapshot.TilesRead != 13 - 3 * Snapshot.MeldCount)
            return Array.Empty<MoveOption>();

        IReadOnlyList<ActionOption> offered = EmjBoardReader.ReadActionOptions();
        string key = $"{Plugin.Cfg.Engine}|{Snapshot.Notation}|{lastDiscardTile}|{string.Join(',', offered.Select(o => o.Label))}";
        if (key == callKey)
            return cachedCall;

        cachedCall = Plugin.Instance.Brain.Current.SuggestCall(Brain.BuildCall(Snapshot, Table, lastDiscardTile, offered));
        callKey = key;
        return cachedCall;
    }

    private static BoardPhase MapPhase(bool present, int state)
    {
        if (!present)
            return BoardPhase.NoMatch;

        // 6 and 30 are the same discard turn; 15 is a call decision; 2/29/32 are result / new-hand screens.
        return state switch
        {
            6 or 30 => BoardPhase.OurTurn,
            15 => BoardPhase.CallOffered,
            2 or 29 or 32 => BoardPhase.BetweenHands,
            _ => BoardPhase.Watching,
        };
    }

    private static bool AddonPresent()
    {
        unsafe
        {
            return EmjBoardReader.TryGetAddon(out _);
        }
    }
}
