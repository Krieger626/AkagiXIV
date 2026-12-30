namespace MahjongXiv.Core.Game;

/// <summary>
/// Diagnostics for the result screens (states 29 and 32): shortly after one appears, and again later, log every
/// clickable control with the text under it, plus all visible texts. This is how the real "Next" button is found,
/// so it can be clicked like a mouse instead of firing a raw callback. Safe to call from several places each frame:
/// it only logs when a result state has been up for the configured delays.
/// </summary>
internal static class ResultScreenProbe
{
    private static readonly long[] DelaysMs = [1800, 6000];

    private static int lastState = int.MinValue;
    private static long enteredAt;
    private static int nextDelay;
    private static int screenCount;

    public static void Tick(int state)
    {
        long now = Environment.TickCount64;
        if (state != lastState)
        {
            lastState = state;
            enteredAt = now;
            nextDelay = 0;
            if (state is 29 or 32)
                screenCount++;
        }

        if (state is not (29 or 32) || nextDelay >= DelaysMs.Length || now - enteredAt < DelaysMs[nextDelay])
            return;

        MjLog.Info($"result-screen probe #{screenCount}: state {state}, +{(now - enteredAt) / 1000.0:0.0}s (table {EmjTableGuard.Current}, addon {EmjBoardReader.CurrentAddonName})");
        EmjClicker.DumpButtons();
        EmjAddonDumper.DumpVisibleTexts();
        nextDelay++;
    }
}
