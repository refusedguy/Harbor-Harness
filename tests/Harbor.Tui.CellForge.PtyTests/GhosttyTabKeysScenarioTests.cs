using TUnit.Assertions;

namespace Harbor.Tui.CellForge.PtyTests;

/// <summary>
///     Ghostty-safe tab keys: terminals that capture Ctrl+Tab / Ctrl+W /
///     Ctrl+1..9 still deliver Alt+1..9, Alt+Left/Right and the Ctrl+X leader.
/// </summary>
public sealed class GhosttyTabKeysScenarioTests : CellForgePtyScenarioBase
{
    private const string FirstAnswer = "FIRST-TAB-ANSWER";

    [Test]
    [Timeout(120_000)]
    public async Task AltDigitAndAltArrows_SwitchBetweenOpenTabs()
    {
        Server.SetResponse("test-model", FirstAnswer);
        await StartAppAsync(100, 30).ConfigureAwait(false);
        _ = await WaitForScreenAsync(
            l => l.Any(x => x.Contains("model: mock/test-model", StringComparison.Ordinal))).ConfigureAwait(false);

        SubmitLine("first tab prompt");
        _ = await WaitForScreenAsync(
            l => l.Any(x => x.Contains(FirstAnswer, StringComparison.Ordinal))
                && l.Any(x => x.Contains("idle", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(20)).ConfigureAwait(false);

        // Ctrl+X n starts a fresh session (the Ghostty-safe new-session chord).
        Session.SendKey("\x18");
        Session.SendKey("n");
        _ = await WaitForScreenAsync(
            l => l.Any(x => x.Contains("Started fresh session", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(15)).ConfigureAwait(false);
        _ = await WaitForScreenAsync(
            l => !l.Any(x => x.Contains(FirstAnswer, StringComparison.Ordinal)),
            TimeSpan.FromSeconds(10)).ConfigureAwait(false);

        // Alt+1 jumps back to the first tab; its transcript is replayed.
        // Keep the ESC byte separate: C# `\x1b1` is the single rune U+01B1.
        Session.SendKey("\u001b1");
        _ = await WaitForScreenAsync(
            l => l.Any(x => x.Contains(FirstAnswer, StringComparison.Ordinal)),
            TimeSpan.FromSeconds(15)).ConfigureAwait(false);

        // Alt+Right cycles to the next tab (the fresh session).
        Session.SendKey("\x1b[1;3C");
        _ = await WaitForScreenAsync(
            l => !l.Any(x => x.Contains(FirstAnswer, StringComparison.Ordinal)),
            TimeSpan.FromSeconds(15)).ConfigureAwait(false);

        // Alt+Left cycles back again.
        Session.SendKey("\x1b[1;3D");
        _ = await WaitForScreenAsync(
            l => l.Any(x => x.Contains(FirstAnswer, StringComparison.Ordinal)),
            TimeSpan.FromSeconds(15)).ConfigureAwait(false);

        await Assert.That(Session.HasExited).IsFalse();
    }
}
