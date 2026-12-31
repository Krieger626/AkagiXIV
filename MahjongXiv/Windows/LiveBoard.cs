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
    ChoosingShape,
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
    private bool loggedStale;
    private string lastHandDetail = string.Empty;
    private string winKey = string.Empty;
    private WinningTilesReport? cachedWinning;
    private string callKey = string.Empty;
    private IReadOnlyList<MoveOption> cachedCall = Array.Empty<MoveOption>();
    private readonly DiscardTracker tracker = new();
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
    public int LastDiscard => tracker.LastDiscard;

    /// <summary>Why no call recommendation is shown while a call popup is up (null otherwise); shown in the UI.</summary>
    public string? CallProblem { get; private set; }
    private string? lastUnknownDiag;
    private string? lastHandDump;

    /// <summary>The ranked moves to show: discards on our turn, call options when a popup is up. Empty otherwise.</summary>
    public IReadOnlyList<MoveOption> Options { get; private set; } = Array.Empty<MoveOption>();

    /// <summary>
    /// Winning tiles of the hand: on a 14-tile turn, of the hand after the recommended discard; on a 13-tile hand,
    /// as is. Null when there is no readable hand. <see cref="WinningTilesReport.Shanten"/> &gt; 0 means not tenpai yet.
    /// </summary>
    public WinningTilesReport? Winning { get; private set; }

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
        if (Present)
            ResultScreenProbe.Tick(State);
        if (!Present)
            EmjBoardReader.ForgetHand();
        CallProblem = null;

        // State 15 lingers after a popup closes and the button labels stay in memory, so confirm the buttons are visible.
        if (Phase == BoardPhase.CallOffered)
        {
            bool up = EmjBoardReader.IsCallPopupVisible(out string why);
            if (!up)
            {
                Phase = BoardPhase.Watching;
                if (!loggedStale)
                {
                    loggedStale = true;
                    MjLog.Info($"call popup not visible (state 15 lingering): {why}");
                }
            }
            else
            {
                loggedStale = false;
            }
        }


        HandComplete = false;
        BestDiscard = -1;
        RonOffered = false;
        Decision = default;
        Options = Array.Empty<MoveOption>();
        Winning = null;
        Table = Present ? EmjBoardReader.TryReadBoard() : null;
        if (!Present)
        {
            tracker.Reset();
            WaitingHand.Reset();
        }
        else
        {
            tracker.Update(Table);
        }

        HandSnapshot snap = default;
        bool read = Present && EmjBoardReader.TryReadHand(out snap);
        HandRead = read;
        Snapshot = read ? snap : default;
        if (Present)
            WaitingHand.Update(State, Snapshot, read, Table);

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

        if (Present && HandRead && Phase == BoardPhase.OurTurn)
        {
            string dump = $"hand dump: read={Snapshot.TilesRead} melds={Snapshot.MeldCount} '{Snapshot.Notation}' {EmjBoardReader.DescribeHandAndMelds()}";
            if (dump != lastHandDump)
            {
                lastHandDump = dump;
                MjLog.Info(dump);
            }
        }

        if (Phase == BoardPhase.CallOffered && HandRead)
            Options = SuggestCall();
        else if (Phase == BoardPhase.ChoosingShape)
            Options = cachedCall; // the shape picker is up: keep showing the ranking so you can see which shape the AI prefers

        if (HandRead && !HandComplete)
            Winning = ComputeWinning();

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

    private WinningTilesReport? ComputeWinning()
    {
        HandSnapshot hand = Snapshot;
        int discard = -1;

        // Off our turn, and after riichi (the hand is locked and slot 13 is only the draw), the live read can carry an
        // extra tile. Use the real waiting hand then, so the waits are those of the 13 tiles actually held.
        bool waiting = Phase != BoardPhase.OurTurn || Table?.OwnRiichi == true;
        if (waiting)
        {
            if (!WaitingHand.TryGet(Snapshot, out hand, out _) || hand.TilesRead != 13 - 3 * hand.MeldCount)
                return null;
        }
        else if (hand.TilesRead == 14 - 3 * hand.MeldCount)
        {
            // 14 tiles: assume the recommended discard (the riichi discard when riichi is advised).
            discard = Decision.Discard >= 0 ? Decision.Discard : BestDiscard;
            if (discard < 0)
                return null;
        }
        else if (hand.TilesRead != 13 - 3 * hand.MeldCount)
        {
            return null;
        }

        int melds = hand.MeldCount;
        string key = $"{hand.Notation}|{melds}|{discard}|{string.Join(',', Table?.Rivers.Select(r => r.Count) ?? [])}|{Table?.DoraIndicators.Count}";
        if (key == winKey)
            return cachedWinning;

        int[]? seen = Table?.BuildSeen(hand.Counts, hand.Melds);
        cachedWinning = WinningTiles.Compute(hand.Counts, discard, hand.Melds, seen, Brain.BuildEvalContext(hand, Table));
        winKey = key;
        return cachedWinning;
        return cachedWinning;
    }

    /// <summary>Fallback ranking (heuristic engine): the top discards, confidence = share of the options' acceptance.</summary>
    private static IReadOnlyList<MoveOption> FromReport(HandReport report)
    {
        var top = report.Discards.Take(3).ToList();
        double total = Math.Max(1, top.Sum(d => d.UkeireCount));
        return top.Select(d => new MoveOption(MoveKind.Discard, d.Tile, d.UkeireCount / total)).ToList();
    }

    private IReadOnlyList<MoveOption> SuggestCall()
    {
        IReadOnlyList<ActionOption> offered = EmjBoardReader.ReadActionOptions();

        // During a call popup the live read shows 14 tiles (one extra in slot 13), so use the derived waiting hand.
        if (!WaitingHand.TryGet(Snapshot, out HandSnapshot hand, out string handSource))
        {
            CallProblem = $"couldn't work out your hand (live read {Snapshot.TilesRead} tiles)";
            return Array.Empty<MoveOption>();
        }

        if (handSource != "live")
        {
            string detail = $"live '{Snapshot.Notation}' read={Snapshot.TilesRead} slot13={(Snapshot.SlotTiles is { Length: > 13 } ? Snapshot.SlotTiles[13] : -2)} -> using {handSource} '{hand.Notation}'";
            if (detail != lastHandDetail)
            {
                lastHandDetail = detail;
                MjLog.Info($"call popup hand: {detail}");
            }
        }

        string handNote = handSource == "live" ? string.Empty : handSource;
        bool pon = offered.Any(o => o.Label.Contains("Pon", StringComparison.OrdinalIgnoreCase));
        int tile = CallTileResolver.Resolve(tracker.LastDiscard, hand, Table, pon, tracker.NewestBySeat, out string how);
        if (tile < 0)
        {
            CallProblem = how;
            string diag = $"call popup: offered tile unknown ({how}); hand '{hand.Notation}' tracked={(tracker.LastDiscard >= 0 ? Tiles.Name(tracker.LastDiscard) : "none")} rivers: {CallTileResolver.DescribeRivers(Table)}";
            if (diag != lastUnknownDiag)
            {
                lastUnknownDiag = diag;
                MjLog.Info(diag);
            }
            return Array.Empty<MoveOption>();
        }

        WaitingHand.NoteOffer(tile, hand);
        string key = $"{Plugin.Cfg.Engine}|{hand.Notation}|{tile}|{string.Join(',', offered.Select(o => o.Label))}";
        if (key == callKey)
            return cachedCall;

        cachedCall = Plugin.Instance.Brain.Current.SuggestCall(Brain.BuildCall(hand, Table, tile, offered));
        callKey = key;
        MjLog.Info($"call suggestion: tile {Tiles.Name(tile)} ({how}{(handNote.Length > 0 ? ", " + handNote : string.Empty)}); " +
                   string.Join(", ", cachedCall.Select(o => $"{o.Kind} {o.Probability:P0}")));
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
            EmjClicker.ChiPickerState => BoardPhase.ChoosingShape,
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
