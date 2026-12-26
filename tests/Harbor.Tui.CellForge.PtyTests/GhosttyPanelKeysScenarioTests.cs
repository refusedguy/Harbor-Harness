using TUnit.Assertions;

namespace Harbor.Tui.CellForge.PtyTests;

/// <summary>
///     Ghostty panel keys end to end: Alt+1 and the kitty CSI-u forms for
///     Ctrl+Shift+D, Alt+T and Ctrl+backtick open a focused panel, Esc closes
///     that panel instead of quitting, and the composer is usable afterwards.
/// </summary>
public sealed class GhosttyPanelKeysScenarioTests : CellForgePtyScenarioBase
{
    [Test]
    [Timeout(150_000)]
    public async Task AltDigitAndKittyChords_OpenPanelsFocused_AndEscCloses()
    {
        await StartAppAsync(108, 34).ConfigureAwait(false);
        _ = await WaitForScreenAsync(
            l => l.Any(x => x.Contains("model: mock/test-model", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(15)).ConfigureAwait(false);

        // Kitty CSI-u Ctrl+Shift+D (D shifted, shift+ctrl) opens Diagnostics focused.
        Session.SendKey("\x1b[100:68;6u");
        _ = await WaitForScreenAsync(
            l => l.Any(x => x.Contains("No diagnostics reported.", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(15)).ConfigureAwait(false);
        _ = await WaitForScreenAsync(
            l => l.Any(x => x.Contains("Panel focused:", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        Session.SendKey("\u001b[27u");
        _ = await WaitForScreenAsync(
            l => !l.Any(x => x.Contains("No diagnostics reported.", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(10)).ConfigureAwait(false);

        // Legacy Alt+1 (ESC + '1') reaches the panel shortcut.
        Session.SendKey("\u001b1");
        _ = await WaitForScreenAsync(
            l => l.Any(x => x.Contains("keymap & panels", StringComparison.Ordinal))
                && l.Any(x => x.Contains("Panel focused:", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(15)).ConfigureAwait(false);
        Session.SendKey("\u001b");
        _ = await WaitForScreenAsync(
            l => !l.Any(x => x.Contains("keymap & panels", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        await Assert.That(Session.HasExited).IsFalse();

        // Kitty Alt+T opens Tools.
        Session.SendKey("\x1b[116;3u");
        _ = await WaitForScreenAsync(
            l => l.Any(x => x.Contains("No tool calls yet.", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(15)).ConfigureAwait(false);

        // Kitty Ctrl+` opens Terminal and closes Tools (single active panel).
        Session.SendKey("\x1b[96;5u");
        _ = await WaitForScreenAsync(
            l => l.Any(x => x.Contains("No live terminal session.", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(15)).ConfigureAwait(false);

        Session.SendKey("\u001b[27u");
        _ = await WaitForScreenAsync(
            l => !l.Any(x => x.Contains("No live terminal session.", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        await Assert.That(Session.HasExited).IsFalse();
        Session.SendKey("focus-ok");
        _ = await WaitForScreenAsync(
            l => l.Any(x => x.Contains("focus-ok", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(10)).ConfigureAwait(false);
    }
}
