using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Utility;
using MahjongXiv.Core;
using MahjongXiv.Core.Game;
using MahjongXiv.Engine;
using MahjongXiv.Engine.Akagi;

namespace MahjongXiv.Windows;

/// <summary>
/// The two-card suggestion view: "Bot status" (round, seat, scores, dora) and "AI recommendation"
/// (ranked moves with confidence bars). Tiles are drawn with the game's own tile icons.
/// </summary>
internal static class SuggestCards
{
    private const int MaxRows = 3;
    private static readonly string[] Winds = ["East", "South", "West", "North"];

    public static void Draw(LiveBoard board, AutoPlayController auto)
    {
        DrawStatusCard(board, auto);
        ImGui.Spacing();
        DrawRecommendationCard(board);
        ImGui.Spacing();
        DrawWinningCard(board);
    }

    // ---- card sizes (the bound ImGui has no auto-resize child flag) ----

    private static float StatusHeight()
        => ImGui.GetTextLineHeightWithSpacing() * 6.4f + 24f * ImGuiHelpers.GlobalScale;

    private static float RecommendationHeight()
        => ImGui.GetTextLineHeightWithSpacing() * 2.2f + MaxRows * (56f * ImGuiHelpers.GlobalScale + ImGui.GetStyle().ItemSpacing.Y) + 24f * ImGuiHelpers.GlobalScale;

    // ---- Bot status ----------------------------------------------------------------

    private static void DrawStatusCard(LiveBoard board, AutoPlayController auto)
    {
        using var style = Styling.PushCardStyle();
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Styling.CardBg);
        ImGui.PushStyleColor(ImGuiCol.Border, Styling.BorderDim);
        if (ImGui.BeginChild("##akx_status", new Vector2(0, StatusHeight()), true))
        {
            string state = auto.Running ? (auto.Mode == PlayMode.Auto ? "Auto-playing" : "Running") : "Stopped";
            Header("Bot status", state, auto.Running ? Styling.AccentMint : Styling.TextMuted, dot: true);

            string seatName = SeatWindName(board);
            ImGui.TextColored(Styling.TextStrong, Plugin.Instance.Brain.Current.Name);
            ImGui.SameLine();
            RightText($"Seat: {seatName}", Styling.AccentBlueSoft);

            ImGui.Spacing();
            float col = ImGui.GetContentRegionAvail().X / 4f;
            Stat("Round", "East", col, first: true);
            Stat("Honba", "—", col);
            Stat("Riichi sticks", "—", col);
            Stat("Seat wind", seatName, col);
            ImGui.Spacing();

            DrawSeatScores(board, col);

        }

        ImGui.EndChild();
        ImGui.PopStyleColor(2);
    }

    private static string SeatWindName(LiveBoard board)
    {
        string? w = board.Table?.Panels[MjConstants.SelfIndex].Wind;
        return string.IsNullOrWhiteSpace(w) ? "—" : w;
    }

    private static void DrawSeatScores(LiveBoard board, float col)
    {
        BoardSnapshot? table = board.Table;
        ImDrawListPtr dl = ImGui.GetWindowDrawList();
        float h = ImGui.GetTextLineHeightWithSpacing() * 2f;
        Vector2 origin = ImGui.GetCursorScreenPos();

        for (int w = 0; w < 4; w++)
        {
            int seat = -1;
            if (table is not null)
                for (int i = 0; i < table.Panels.Count; i++)
                    if (string.Equals(table.Panels[i].Wind, Winds[w], StringComparison.OrdinalIgnoreCase))
                        seat = i;

            Vector2 min = origin + new Vector2(col * w, 0);
            Vector2 max = min + new Vector2(col - 4f, h);
            bool self = seat == MjConstants.SelfIndex;
            if (self)
                dl.AddRectFilled(min, max, ImGui.GetColorU32(Styling.WithAlpha(Styling.AccentBlue, 0.22f)), 5f);

            string score = seat >= 0 ? table!.Panels[seat].Score.ToString("N0") : "—";
            DrawCentered(dl, Winds[w], min, max.X - min.X, 2f, self ? Styling.TextStrong : Styling.TextDim);
            DrawCentered(dl, score, min, max.X - min.X, ImGui.GetTextLineHeightWithSpacing(), self ? Styling.TextStrong : Styling.TextSecondary);
        }

        ImGui.Dummy(new Vector2(0, h));
    }

    private static void DrawCentered(ImDrawListPtr dl, string text, Vector2 cellMin, float width, float yOffset, Vector4 color)
    {
        float tw = ImGui.CalcTextSize(text).X;
        dl.AddText(cellMin + new Vector2(Math.Max(0f, (width - tw) * 0.5f), yOffset), ImGui.GetColorU32(color), text);
    }

    // ---- AI recommendation ---------------------------------------------------------

    private static void DrawRecommendationCard(LiveBoard board)
    {
        using var style = Styling.PushCardStyle();
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Styling.CardBg);
        ImGui.PushStyleColor(ImGuiCol.Border, Styling.BorderDim);
        if (ImGui.BeginChild("##akx_reco", new Vector2(0, RecommendationHeight()), true))
        {
            IReadOnlyList<MoveOption> options = board.HandComplete
                ? new[] { new MoveOption(MoveKind.Tsumo, -1, 1.0) }
                : board.Options;

            int shown = Math.Min(MaxRows, options.Count);
            Header("AI recommendation", shown > 0 ? $"{shown} option{(shown == 1 ? string.Empty : "s")}" : string.Empty, Styling.TextDim, dot: false);

            if (Plugin.Cfg.HighlightSuggestedTile is var tint)
            {
                bool t = tint;
                if (ImGui.Checkbox("Tile tint", ref t))
                {
                    Plugin.Cfg.HighlightSuggestedTile = t;
                    Plugin.Cfg.Save();
                }
            }

            if (shown == 0)
            {
                if (board.Phase == BoardPhase.CallOffered && board.CallProblem is { } problem)
                    ImGui.TextColored(Styling.AccentAmber, $"Call offered, no recommendation: {problem}.");
                else
                    ImGui.TextColored(Styling.TextDim, board.Present
                        ? "Waiting for your turn or a call…"
                        : "Open a Doman Mahjong table to see recommendations.");
            }

            for (int i = 0; i < shown; i++)
                DrawOptionRow(i, options[i]);
        }

        ImGui.EndChild();
        ImGui.PopStyleColor(2);
    }

    private static void DrawOptionRow(int index, MoveOption option)
    {
        ImDrawListPtr dl = ImGui.GetWindowDrawList();
        float scale = ImGuiHelpers.GlobalScale;
        float rowH = 56f * scale;
        Vector2 min = ImGui.GetCursorScreenPos();
        float width = ImGui.GetContentRegionAvail().X;
        Vector2 max = min + new Vector2(width, rowH);

        if (index == 0)
            dl.AddRectFilled(min, max, ImGui.GetColorU32(Styling.WithAlpha(Styling.AccentAmber, 0.16f)), 5f);

        float x = min.X + 6f * scale;
        float midY = min.Y + rowH * 0.5f;

        string rank = $"#{index + 1}";
        dl.AddText(new Vector2(x, midY - ImGui.GetTextLineHeight() * 0.5f), ImGui.GetColorU32(Styling.TextMuted), rank);
        x += 28f * scale;

        // Action pill
        string label = LabelFor(option);
        Vector2 ts = ImGui.CalcTextSize(label);
        Vector2 pillMin = new(x, midY - ts.Y * 0.5f - 3f * scale);
        Vector2 pillMax = new(x + ts.X + 14f * scale, midY + ts.Y * 0.5f + 3f * scale);
        dl.AddRectFilled(pillMin, pillMax, ImGui.GetColorU32(Styling.WithAlpha(Styling.White, 0.10f)), 5f);
        dl.AddText(new Vector2(pillMin.X + 7f * scale, midY - ts.Y * 0.5f), ImGui.GetColorU32(Styling.TextSecondary), label);
        x = pillMax.X + 8f * scale;

        // Chi: the three tiles of the run as pictures, the tile being called highlighted
        if (option.Kind == MoveKind.Chi && option.RunStart >= 0)
        {
            float ch = 38f * scale;
            float cw = ch * 0.74f;
            for (int k = 0; k < 3; k++)
            {
                int t = option.RunStart + k;
                Vector2 cmin = new(x, midY - ch * 0.5f);
                if (!DrawTileAt(t, cmin, ch))
                    dl.AddText(new Vector2(x, midY - ImGui.GetTextLineHeight() * 0.5f), ImGui.GetColorU32(Styling.TextStrong), Tiles.Name(t));
                if (t == option.Tile)
                    dl.AddRect(cmin - new Vector2(1f, 1f), cmin + new Vector2(cw + 1f, ch + 1f), ImGui.GetColorU32(Styling.AccentAmber), 3f, ImDrawFlags.None, 2f * scale);
                x += cw + 2f * scale;
            }

            x += 6f * scale;
        }
        // Tile (icon), or the chi shape as text
        else if (option.Tile >= 0 && option.Kind is MoveKind.Discard or MoveKind.Riichi or MoveKind.Pon or MoveKind.Kan or MoveKind.Chi)
        {
            float th = 46f * scale;
            Vector2 tmin = new(x, midY - th * 0.5f);
            if (DrawTileAt(option.Tile, tmin, th))
                x += th * 0.74f + 8f * scale;
            else
            {
                string name = Tiles.Name(option.Tile);
                dl.AddText(new Vector2(x, midY - ImGui.GetTextLineHeight() * 0.5f), ImGui.GetColorU32(Styling.TextStrong), name);
                x += ImGui.CalcTextSize(name).X + 8f * scale;
            }
        }

        // Percentage (right) and bar (middle)
        string pct = $"{Math.Round(option.Probability * 100):0}%";
        float pw = ImGui.CalcTextSize(pct).X;
        dl.AddText(new Vector2(max.X - pw - 8f * scale, midY - ImGui.GetTextLineHeight() * 0.5f), ImGui.GetColorU32(index == 0 ? Styling.TextStrong : Styling.TextSecondary), pct);

        float barRight = max.X - pw - 18f * scale;
        float barLeft = Math.Min(x + 4f * scale, barRight - 20f * scale);
        float barH = 5f * scale;
        Vector2 b0 = new(barLeft, midY - barH * 0.5f);
        Vector2 b1 = new(barRight, midY + barH * 0.5f);
        dl.AddRectFilled(b0, b1, ImGui.GetColorU32(Styling.SliderBg), barH);
        float fill = (float)Math.Clamp(option.Probability, 0.0, 1.0);
        if (fill > 0.01f)
            dl.AddRectFilled(b0, new Vector2(b0.X + (b1.X - b0.X) * fill, b1.Y),
                ImGui.GetColorU32(index == 0 ? Styling.AccentMint : Styling.AccentRose), barH);

        ImGui.Dummy(new Vector2(width, rowH));
    }

    private static string LabelFor(MoveOption o) => o.Kind switch
    {
        MoveKind.Discard => "Discard",
        MoveKind.Riichi => "Riichi",
        MoveKind.Pon => "Pon",
        MoveKind.Chi => "Chi",
        MoveKind.Kan => "Kan",
        MoveKind.Pass => "Pass",
        MoveKind.Ron => "Ron",
        MoveKind.Tsumo => "Tsumo",
        _ => o.Kind.ToString(),
    };

    // ---- Winning tiles -------------------------------------------------------------

    private const int MaxWinRows = 6;

    private static float WinningHeight(WinningTilesReport? w)
    {
        float scale = ImGuiHelpers.GlobalScale;
        float line = ImGui.GetTextLineHeightWithSpacing();
        int rows = w is { Tiles.Count: > 0 } ? Math.Min(MaxWinRows, w.Tiles.Count) : 0;
        float body = rows > 0 ? rows * (46f * scale + ImGui.GetStyle().ItemSpacing.Y) + (w!.Tiles.Count > MaxWinRows ? line : 0f) : line;
        return line * 1.4f + body + 22f * scale;
    }

    private static void DrawWinningCard(LiveBoard board)
    {
        WinningTilesReport? w = board.Winning;
        using var style = Styling.PushCardStyle();
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Styling.CardBg);
        ImGui.PushStyleColor(ImGuiCol.Border, Styling.BorderDim);
        if (ImGui.BeginChild("##akx_win", new Vector2(0, WinningHeight(w)), true))
        {
            string right = w is { Shanten: 0, TotalLeft: > 0 }
                ? $"{w.TotalLeft} left · {w.TotalProbability * 100:0.#}%"
                : string.Empty;
            Header("Winning tiles", right, Styling.AccentMint, dot: false);

            if (w is null)
            {
                ImGui.TextColored(Styling.TextDim, board.Present ? "Waiting for your hand…" : "Open a Doman Mahjong table.");
            }
            else if (w.Shanten != 0)
            {
                string s = w.Shanten > 0 ? $"{w.Shanten}-shanten" : "no wait";
                ImGui.TextColored(Styling.TextDim, w.AfterDiscard >= 0
                    ? $"Not tenpai after discarding {Tiles.Name(w.AfterDiscard)} ({s})."
                    : $"Not tenpai yet ({s}).");
            }
            else
            {
                if (w.AfterDiscard >= 0)
                    ImGui.TextColored(Styling.TextMuted, $"After discarding {Tiles.Name(w.AfterDiscard)} · chance per draw from {w.Unseen} unseen tiles");
                else
                    ImGui.TextColored(Styling.TextMuted, $"Chance per draw from {w.Unseen} unseen tiles");

                int shown = Math.Min(MaxWinRows, w.Tiles.Count);
                for (int i = 0; i < shown; i++)
                    DrawWinRow(w.Tiles[i], w.Unseen);
                if (w.Tiles.Count > shown)
                    ImGui.TextColored(Styling.TextMuted, $"+{w.Tiles.Count - shown} more");
            }
        }

        ImGui.EndChild();
        ImGui.PopStyleColor(2);
    }

    private static void DrawWinRow(WinningTile tile, int unseen)
    {
        ImDrawListPtr dl = ImGui.GetWindowDrawList();
        float scale = ImGuiHelpers.GlobalScale;
        float rowH = 46f * scale;
        Vector2 min = ImGui.GetCursorScreenPos();
        float width = ImGui.GetContentRegionAvail().X;
        Vector2 max = min + new Vector2(width, rowH);
        float midY = min.Y + rowH * 0.5f;
        bool live = tile.HasYaku && tile.Left > 0;
        Vector4 text = live ? Styling.TextStrong : Styling.TextMuted;

        float x = min.X + 6f * scale;
        float th = 38f * scale;
        if (DrawTileAt(tile.Tile, new Vector2(x, midY - th * 0.5f), th))
            x += th * 0.74f + 10f * scale;
        else
        {
            string name = Tiles.Name(tile.Tile);
            dl.AddText(new Vector2(x, midY - ImGui.GetTextLineHeight() * 0.5f), ImGui.GetColorU32(text), name);
            x += ImGui.CalcTextSize(name).X + 10f * scale;
        }

        string left = tile.HasYaku ? $"{tile.Left} left" : "no yaku";
        dl.AddText(new Vector2(x, midY - ImGui.GetTextLineHeight() * 0.5f), ImGui.GetColorU32(live ? Styling.TextSecondary : Styling.TextMuted), left);

        string pct = $"{tile.Probability * 100:0.#}%";
        float pw = ImGui.CalcTextSize(pct).X;
        dl.AddText(new Vector2(max.X - pw - 8f * scale, midY - ImGui.GetTextLineHeight() * 0.5f), ImGui.GetColorU32(text), pct);

        // Bar: this tile's share of a certain draw (scaled so the best tile fills ~the width)
        float barLeft = x + ImGui.CalcTextSize("00 left").X + 12f * scale;
        float barRight = max.X - pw - 18f * scale;
        if (barRight - barLeft > 20f * scale)
        {
            float barH = 5f * scale;
            Vector2 b0 = new(barLeft, midY - barH * 0.5f);
            Vector2 b1 = new(barRight, midY + barH * 0.5f);
            dl.AddRectFilled(b0, b1, ImGui.GetColorU32(Styling.SliderBg), barH);
            float fill = Math.Clamp((float)tile.Probability * 6f, 0f, 1f);
            if (live && fill > 0.01f)
                dl.AddRectFilled(b0, new Vector2(b0.X + (b1.X - b0.X) * fill, b1.Y), ImGui.GetColorU32(Styling.AccentMint), barH);
        }

        ImGui.Dummy(new Vector2(width, rowH));
    }

    // ---- small widgets -------------------------------------------------------------

    private static void Header(string title, string right, Vector4 rightColor, bool dot)
    {
        ImGui.TextColored(Styling.AccentSoft, title);
        if (right.Length == 0)
            return;
        ImGui.SameLine();
        RightText(dot ? $"● {right}" : right, rightColor);
    }

    private static void RightText(string text, Vector4 color)
    {
        float w = ImGui.CalcTextSize(text).X;
        float x = ImGui.GetWindowContentRegionMax().X - w;
        if (x > ImGui.GetCursorPosX())
            ImGui.SetCursorPosX(x);
        ImGui.TextColored(color, text);
    }

    private static void Stat(string label, string value, float width, bool first = false)
    {
        if (!first)
            ImGui.SameLine(0, 0);
        ImGui.BeginGroup();
        ImGui.TextColored(Styling.TextDim, label);
        ImGui.TextColored(Styling.TextStrong, value);
        ImGui.EndGroup();
        // advance to the next column
        ImGui.SameLine(0, 0);
        ImGui.Dummy(new Vector2(Math.Max(0f, width - ImGui.GetItemRectSize().X), 0));
    }

    /// <summary>Draw a tile with the game's tile icon in the layout flow. Falls back to text.</summary>
    private static void DrawTile(int tile, bool aka, float height)
    {
        float h = height * ImGuiHelpers.GlobalScale;
        Vector2 min = ImGui.GetCursorScreenPos();
        if (DrawTileAt(tile, min, h, aka))
            ImGui.Dummy(new Vector2(h * 0.74f, h));
        else
            ImGui.TextColored(Styling.TextStrong, Tiles.Name(tile));
    }

    private static bool DrawTileAt(int tile, Vector2 min, float height, bool aka = false)
    {
        int icon = EmjTiles.ToIconId(tile, aka);
        if (icon < 0)
            return false;

        ISharedImmediateTexture shared = Plugin.TextureProvider.GetFromGameIcon(new GameIconLookup((uint)icon));
        if (!shared.TryGetWrap(out var wrap, out _) || wrap is null)
            return false;

        // Tile icons are portrait; keep the aspect of the source texture.
        float aspect = wrap.Height > 0 ? (float)wrap.Width / wrap.Height : 0.74f;
        Vector2 max = min + new Vector2(height * aspect, height);
        ImGui.GetWindowDrawList().AddImage(wrap.Handle, min, max);
        return true;
    }
}
