using System.Text;
using System.Text.Json;

namespace MahjongXiv.Engine.Akagi;

/// <summary>Akagi 4-player action ids (riichienv-core's canonical encoding).</summary>
public static class AkagiAction
{
    public static int Discard(int tile34) => tile34;            // 0-33
    public const int Riichi = 37;
    public const int ChiLow = 38, ChiMid = 39, ChiHigh = 40;
    public const int Pon = 41;
    public static int Kan(int tile34) => 42 + tile34;           // 42-75
    public const int Hora = 79;
    public const int Kyushu = 80;
    public const int Pass = 81;
}

/// <summary>
/// Builds the stateless <c>eval</c> request for the Akagi helper from what the plugin can read off the
/// table. The network's input is count/flag features, not event order, so no mjai history is needed
/// (see akagi_bot/src/snapshot.rs).
/// </summary>
public static class SnapshotBuilder
{
    public static string Build(
        ReadOnlySpan<int> concealed, IReadOnlyList<Meld> melds, EvalContext ctx, TableContext? table,
        int drawnTile, int lastDiscard, IReadOnlyList<int> legalIds)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteString("type", "eval");

            w.WriteStartArray("legal");
            foreach (int id in legalIds)
                w.WriteNumberValue(id);
            w.WriteEndArray();

            w.WriteStartObject("snapshot");

            w.WriteStartArray("hand");
            int total = 0;
            for (int t = 0; t < Tiles.TypeCount; t++)
                for (int c = 0; c < concealed[t]; c++)
                {
                    w.WriteNumberValue(t);
                    total++;
                }
            w.WriteEndArray();

            w.WriteStartArray("aka");
            if (ctx.AkaByType is { } aka)
                for (int t = 0; t < Tiles.TypeCount && t < aka.Count; t++)
                    for (int c = 0; c < aka[t]; c++)
                        w.WriteNumberValue(t);
            w.WriteEndArray();

            if (drawnTile >= 0)
                w.WriteNumber("drawn", drawnTile);

            // riichienv only fills waits/tenpai when the hand is 13 tiles (counting melds as 3); mirror that.
            bool thirteen = total + 3 * melds.Count == 13;
            bool tenpai = false;
            w.WriteStartArray("waits");
            if (thirteen)
            {
                Acceptance acc = UkeireCalculator.Accept(concealed, melds.Count);
                if (acc.Shanten == 0)
                {
                    tenpai = true;
                    foreach (AcceptTile a in acc.Tiles)
                        w.WriteNumberValue(a.Tile);
                }
            }
            w.WriteEndArray();
            w.WriteBoolean("is_tenpai", tenpai);

            w.WriteStartArray("dora");
            if (ctx.DoraIndicators is { } dora)
                foreach (int d in dora)
                    w.WriteNumberValue(d);
            w.WriteEndArray();

            w.WriteStartArray("seats");
            for (int s = 0; s < 4; s++)
            {
                w.WriteStartObject();
                w.WriteStartArray("discards");
                if (table is not null && s < table.Rivers.Count)
                    foreach (int t in table.Rivers[s])
                        w.WriteNumberValue(t);
                w.WriteEndArray();

                w.WriteStartArray("melds");
                if (s == 0)
                {
                    foreach (Meld m in melds)
                        foreach (int t in m.Tiles)
                            w.WriteNumberValue(t);
                }
                else if (table?.MeldTiles is { } mt && s < mt.Count)
                {
                    foreach (int t in mt[s])
                        w.WriteNumberValue(t);
                }
                w.WriteEndArray();

                w.WriteBoolean("riichi", table is not null && s < table.Riichi.Count && table.Riichi[s]);
                w.WriteNumber("score", table is not null && s < table.Scores.Count ? table.Scores[s] : 25000);
                w.WriteEndObject();
            }
            w.WriteEndArray();

            if (lastDiscard >= 0)
                w.WriteNumber("last_discard", lastDiscard);
            w.WriteNumber("round_wind", ctx.RoundWind);
            w.WriteNumber("seat_wind", ctx.SeatWind);
            w.WriteNumber("honba", table?.Honba ?? 0);
            w.WriteNumber("riichi_sticks", table?.RiichiSticks ?? 0);
            w.WriteNumber("kyoku", table?.Kyoku ?? ctx.RoundWind * 4);

            w.WriteEndObject(); // snapshot
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }
}
