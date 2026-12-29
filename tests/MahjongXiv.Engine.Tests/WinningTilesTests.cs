using MahjongXiv.Engine;
using Xunit;

namespace MahjongXiv.Engine.Tests;

public class WinningTilesTests
{
    [Fact]
    public void Tenpai13_ListsWaits_WithLeftCountsAndProbability()
    {
        // 234m 567p 789s 11z + 45m... ryanmen 3-6m on a 13-tile hand
        int[] hand = Tiles.ParseCounts("234m567p789s4m5m11z");
        WinningTilesReport r = WinningTiles.Compute(hand, -1, Array.Empty<Meld>(), null, new EvalContext());
        Assert.Equal(0, r.Shanten);
        Assert.Contains(r.Tiles, t => t.Tile == Tiles.Index("3m") && t.HasYaku);
        Assert.Contains(r.Tiles, t => t.Tile == Tiles.Index("6m"));
        Assert.True(r.TotalProbability > 0);
        Assert.Equal(r.TotalLeft, r.Tiles.Where(t => t.HasYaku).Sum(t => t.Left));
    }

    [Fact]
    public void FourteenTiles_AssumesTheDiscard()
    {
        int[] hand = Tiles.ParseCounts("234m567p789s4m5m11z9s");
        WinningTilesReport r = WinningTiles.Compute(hand, Tiles.Index("9s"), Array.Empty<Meld>(), null, new EvalContext());
        Assert.Equal(0, r.Shanten);
        Assert.Equal(Tiles.Index("9s"), r.AfterDiscard);
        Assert.NotEmpty(r.Tiles);
    }

    [Fact]
    public void LeftCounts_UseTheSeenArray()
    {
        int[] hand = Tiles.ParseCounts("234m567p789s4m5m11z");
        int[] seen = (int[])hand.Clone();
        seen[Tiles.Index("3m")] = 4; // all four 3m visible: a dead wait
        WinningTilesReport r = WinningTiles.Compute(hand, -1, Array.Empty<Meld>(), seen, new EvalContext());
        WinningTile three = r.Tiles.Single(t => t.Tile == Tiles.Index("3m"));
        Assert.Equal(0, three.Left);
        Assert.Equal(0.0, three.Probability);
    }

    [Fact]
    public void NotTenpai_ReturnsNoTiles()
    {
        int[] hand = Tiles.ParseCounts("1357m2468p135s1z");
        WinningTilesReport r = WinningTiles.Compute(hand, -1, Array.Empty<Meld>(), null, new EvalContext());
        Assert.True(r.Shanten > 0);
        Assert.Empty(r.Tiles);
    }

    [Fact]
    public void OpenHandWithoutYaku_WaitIsMarkedAndExcluded()
    {
        // open hand (pon of 9s), no yakuhai, not all simples -> the wait can never win
        var pon = new Meld(MeldKind.Pon, new[] { Tiles.Index("9s"), Tiles.Index("9s"), Tiles.Index("9s") });
        int[] hand = Tiles.ParseCounts("234m567p4m5m11z");
        var ctx = new EvalContext { Closed = false };
        WinningTilesReport r = WinningTiles.Compute(hand, -1, new[] { pon }, null, ctx);
        Assert.Equal(0, r.Shanten);
        Assert.All(r.Tiles, t => Assert.False(t.HasYaku));
        Assert.Equal(0, r.TotalLeft);
        Assert.Equal(0.0, r.TotalProbability);
    }
}
