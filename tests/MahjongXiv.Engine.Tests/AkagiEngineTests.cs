using System.Text.Json;
using MahjongXiv.Engine;
using MahjongXiv.Engine.Akagi;
using Xunit;

namespace MahjongXiv.Engine.Tests;

public class AkagiEngineTests
{
    /// <summary>Scorer that returns fixed probabilities (by action id); ids not listed get 0.001.</summary>
    private sealed class FakeScorer(Dictionary<int, double> probs) : IAkagiScorer
    {
        public string? LastRequest { get; private set; }

        public IReadOnlyDictionary<int, double>? Eval(string requestJson)
        {
            LastRequest = requestJson;
            using JsonDocument doc = JsonDocument.Parse(requestJson);
            var result = new Dictionary<int, double>();
            foreach (JsonElement id in doc.RootElement.GetProperty("legal").EnumerateArray())
                result[id.GetInt32()] = probs.GetValueOrDefault(id.GetInt32(), 0.001);
            return result;
        }
    }

    private sealed class NullScorer : IAkagiScorer
    {
        public IReadOnlyDictionary<int, double>? Eval(string requestJson) => null;
    }

    private static TurnInput Turn(string hand14, EvalContext? ctx = null, bool riichiAvailable = true)
        => new()
        {
            Counts14 = Tiles.ParseCounts(hand14),
            Context = ctx ?? new EvalContext(),
            RiichiAvailable = riichiAvailable,
        };

    [Fact]
    public void FallsBackToHeuristic_WhenHelperGivesNoAnswer()
    {
        TurnInput input = Turn("123m456p789s1122z3z");
        TurnDecision viaAkagi = new AkagiEngine(new NullScorer()).DecideTurn(input);
        TurnDecision heuristic = TurnPolicy.Decide(input);
        Assert.Equal(heuristic, viaAkagi);
    }

    [Fact]
    public void NetPreference_BreaksTiesBetweenEquallyValuedDiscards()
    {
        // 3z and 4z (West/North, both useless here) are equivalent discards for the evaluator;
        // the network's preference decides.
        TurnInput input = Turn("123m456p789s11z3z4z");
        int west = Tiles.Index("3z"), north = Tiles.Index("4z");

        var wantsNorth = new AkagiEngine(new FakeScorer(new() { [north] = 0.9, [west] = 0.05 }));
        var wantsWest = new AkagiEngine(new FakeScorer(new() { [west] = 0.9, [north] = 0.05 }));

        Assert.Equal(north, wantsNorth.DecideTurn(input).Discard);
        Assert.Equal(west, wantsWest.DecideTurn(input).Discard);
    }

    [Fact]
    public void YakulessOpenTenpai_IsRejected_EvenIfNetLikesIt()
    {
        // Open hand (pon of 9s). The net strongly prefers cutting a haku; the decision must still be legal
        // and never declare riichi on an open hand.
        var pon = new Meld(MeldKind.Pon, new[] { Tiles.Index("9s"), Tiles.Index("9s"), Tiles.Index("9s") });
        TurnInput input = new()
        {
            Counts14 = Tiles.ParseCounts("123m1456p5566z"),
            Melds = new[] { pon },
            Context = new EvalContext { Closed = false },
            RiichiAvailable = false,
        };
        int haku = Tiles.Index("5z");
        var engine = new AkagiEngine(new FakeScorer(new() { [haku] = 0.95 }));
        TurnDecision d = engine.DecideTurn(input);
        Assert.NotEqual(-1, d.Discard);
        Assert.False(d.DeclareRiichi); // open hand can never riichi
    }

    [Fact]
    public void ClosedTenpai_WithNoDamaYaku_ForcesRiichi_EvenWhenNetPrefersDiscarding()
    {
        // 234m 567p 789s 45m... tenpai on 3-6m with no yaku (no riichi, no tanyao due to 789s, no pinfu-less...).
        TurnInput input = Turn("234m567p789s4455m1z");
        // Net says "just discard 1z" (high p) and gives riichi a low p.
        int east = Tiles.Index("1z");
        var engine = new AkagiEngine(new FakeScorer(new() { [east] = 0.9, [AkagiAction.Riichi] = 0.05 }));
        TurnDecision d = engine.DecideTurn(input);
        Assert.True(d.DeclareRiichi, d.Reason);
        Assert.Equal(east, d.Discard);
    }

    [Fact]
    public void Pon_IsRefused_WhenNoYakuPathEvenIfNetWantsIt()
    {
        var scorer = new FakeScorer(new() { [AkagiAction.Pon] = 0.99, [AkagiAction.Pass] = 0.01 });
        var engine = new AkagiEngine(scorer);
        // ponning 2m: no yakuhai, no dora -> open hand cannot win
        var input = new PonInput
        {
            Counts13 = Tiles.ParseCounts("22558m345p567s55z"),
            Tile = Tiles.Index("2m"),
            Context = new EvalContext(),
        };
        Assert.False(engine.ShouldPon(input));
        Assert.Null(scorer.LastRequest); // vetoed before asking the net
    }

    [Fact]
    public void Pon_Yakuhai_FollowsTheNet()
    {
        var input = new PonInput
        {
            Counts13 = Tiles.ParseCounts("22558m345p567s55z"),
            Tile = Tiles.Index("5z"),
            Context = new EvalContext(),
        };
        Assert.True(new AkagiEngine(new FakeScorer(new() { [AkagiAction.Pon] = 0.9, [AkagiAction.Pass] = 0.1 })).ShouldPon(input));
        Assert.False(new AkagiEngine(new FakeScorer(new() { [AkagiAction.Pon] = 0.1, [AkagiAction.Pass] = 0.9 })).ShouldPon(input));
    }

    [Fact]
    public void Snapshot_OmitsWaits_OnFourteenTileHand_AndKeepsAka()
    {
        var ctx = new EvalContext { AkaByType = new int[Tiles.TypeCount].Select((_, i) => i == 4 ? 1 : 0).ToArray() };
        string json = SnapshotBuilder.Build(Tiles.ParseCounts("123m456p789s11z345z"), Array.Empty<Meld>(), ctx, null, 3, -1, new[] { 0, 37 });
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement snap = doc.RootElement.GetProperty("snapshot");
        Assert.Equal(14, snap.GetProperty("hand").GetArrayLength());
        Assert.Equal(0, snap.GetProperty("waits").GetArrayLength());
        Assert.False(snap.GetProperty("is_tenpai").GetBoolean());
        Assert.Equal(4, snap.GetProperty("seats").GetArrayLength());
        Assert.Equal(1, snap.GetProperty("aka").GetArrayLength());
    }

    [Fact]
    public void Snapshot_ThirteenTileTenpai_ReportsWaits()
    {
        string json = SnapshotBuilder.Build(Tiles.ParseCounts("234m567p789s4455m"), Array.Empty<Meld>(), new EvalContext(), null, -1, -1, new[] { 81 });
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement snap = doc.RootElement.GetProperty("snapshot");
        Assert.True(snap.GetProperty("is_tenpai").GetBoolean());
        Assert.True(snap.GetProperty("waits").GetArrayLength() > 0);
    }

    [Fact]
    public void Turn_ReturnsRankedOptions_SummingToOne_BestFirst()
    {
        TurnInput input = Turn("123m456p789s11z3z4z");
        int north = Tiles.Index("4z");
        var engine = new AkagiEngine(new FakeScorer(new() { [north] = 0.9 }));
        TurnDecision d = engine.DecideTurn(input);
        Assert.NotNull(d.Options);
        Assert.Equal(north, d.Options![0].Tile);
        Assert.Equal(1.0, d.Options.Sum(o => o.Probability), 3);
        Assert.True(d.Options[0].Probability >= d.Options[1].Probability);
    }

    [Fact]
    public void Riichi_AppearsAsTopOption_WhenChosen()
    {
        TurnInput input = Turn("234m567p789s4455m1z");
        var engine = new AkagiEngine(new FakeScorer(new() { [Tiles.Index("1z")] = 0.9, [AkagiAction.Riichi] = 0.05 }));
        TurnDecision d = engine.DecideTurn(input);
        Assert.Equal(MoveKind.Riichi, d.Options![0].Kind);
    }

    private static CallInput Call(string hand13, string tile, bool pon = false, bool chi = false, bool kan = false, bool ron = false)
        => new()
        {
            Counts13 = Tiles.ParseCounts(hand13),
            Tile = Tiles.Index(tile),
            Context = new EvalContext(),
            CanPon = pon,
            CanChi = chi,
            CanKan = kan,
            CanRon = ron,
        };

    [Fact]
    public void CallSuggestion_RonIsAlwaysTheOnlyOption()
    {
        var engine = new AkagiEngine(new FakeScorer(new()));
        IReadOnlyList<MoveOption> o = engine.SuggestCall(Call("234m567p789s4455m", "4m", pon: true, ron: true));
        Assert.Single(o);
        Assert.Equal(MoveKind.Ron, o[0].Kind);
    }

    [Fact]
    public void CallSuggestion_RanksPonAbovePass_WhenNetAndYakuAgree_AndListsChiShapes()
    {
        var scorer = new FakeScorer(new() { [AkagiAction.Pon] = 0.8, [AkagiAction.Pass] = 0.2 });
        var engine = new AkagiEngine(scorer);
        // haku pair + haku offered: yakuhai pon is always live
        IReadOnlyList<MoveOption> pon = engine.SuggestCall(Call("22558m345p567s55z", "5z", pon: true));
        Assert.Equal(MoveKind.Pon, pon[0].Kind);
        Assert.Equal(1.0, pon.Sum(x => x.Probability), 3);

        // chi offered on 3m with 4m5m in hand -> only the "low" shape is a legal chi variant here
        IReadOnlyList<MoveOption> chi = engine.SuggestCall(Call("4558m345p567s55z", "3m", chi: true));
        Assert.Contains(chi, x => x.Kind == MoveKind.Chi && x.Detail == "3m4m5m");
        Assert.DoesNotContain(chi, x => x.Kind == MoveKind.Chi && x.Detail != "3m4m5m");
    }

    [Fact]
    public void CallSuggestion_CrushesPon_WhenNoYakuPath()
    {
        var scorer = new FakeScorer(new() { [AkagiAction.Pon] = 0.95, [AkagiAction.Pass] = 0.05 });
        var engine = new AkagiEngine(scorer);
        IReadOnlyList<MoveOption> o = engine.SuggestCall(Call("22558m345p567s55z", "2m", pon: true));
        Assert.Equal(MoveKind.Pass, o[0].Kind);
    }

    [Fact]
    public void RealHelper_AgreesWithEventPath_OnOpeningHand()
    {
        string? exe = AkagiBotClient.FindExecutable(null);
        if (exe is null)
            return; // helper not built on this machine; covered by `cargo build --release` in akagi_bot

        using var client = new AkagiBotClient(exe);
        // Same position as the Rust cross-check: South (28) scored 0.7894 by the event-driven engine.
        string json = SnapshotBuilder.Build(
            Tiles.ParseCounts("123m567p2349s1127z"),
            Array.Empty<Meld>(), new EvalContext(), null, -1, -1, new[] { 26, 27, 28, 33 });
        IReadOnlyDictionary<int, double>? probs = client.Eval(json);
        Assert.NotNull(probs);
        Assert.Equal(1.0, probs!.Values.Sum(), 3);
        Assert.Equal(28, probs.OrderByDescending(kv => kv.Value).First().Key); // South wind, as in the event path
    }
}
