using TUnit.Assertions;

namespace Harbor.Tui.CellForge.PtyTests;

/// <summary>
///     Ctrl+S opens the shared large sessions picker; the header search, scope
///     toggle and footer keymap are painted, and Esc returns to the composer.
/// </summary>
public sealed class SessionsPickerScenarioTests : CellForgePtyScenarioBase
{
    [Test]
    [Timeout(120_000)]
    public async Task CtrlS_OpensSessionsPicker_AndEscReturnsToComposer()
    {
        await StartAppAsync(108, 34).ConfigureAwait(false);
        _ = await WaitForScreenAsync(
            l => l.Any(x => x.Contains("Ask anything...", StringComparison.Ordinal))
                || l.Any(x => x.Contains("model: mock/test-model", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(15)).ConfigureAwait(false);

        Session.SendKey("\x13");
        string[] picker = await WaitForScreenAsync(
            l => l.Any(x => x.Contains("SESSIONS", StringComparison.Ordinal))
                && l.Any(x => x.Contains("Ctrl+R rename", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(15)).ConfigureAwait(false);
        await Assert.That(picker.Any(x => x.Contains("Search sessions", StringComparison.Ordinal))).IsTrue()
            .Because($"picker header shows search; screen:\n{ScreenText}");
        await Assert.That(picker.Any(x => x.Contains("Current project", StringComparison.Ordinal))).IsTrue()
            .Because($"picker header shows the scope toggle; screen:\n{ScreenText}");

        Session.SendKey("\x1b");
        _ = await WaitForScreenAsync(
            l => !l.Any(x => x.Contains("Ctrl+R rename", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        Session.SendKey("focus-ok");
        _ = await WaitForScreenAsync(
            l => l.Any(x => x.Contains("focus-ok", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(10)).ConfigureAwait(false);
    }
}
