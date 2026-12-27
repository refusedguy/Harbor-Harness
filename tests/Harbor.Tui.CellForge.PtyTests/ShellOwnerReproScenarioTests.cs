using TUnit.Assertions;

namespace Harbor.Tui.CellForge.PtyTests;

/// <summary>
/// W16 owner repro: Welcome → Ctrl+P → panels → Diagnostics → Enter → Ctrl+P
/// at 80×24, 108×34 and 140×40. The panel opens in its promoted slot
/// (full page / main page / right dock), the welcome stage keeps its chrome
/// without the sessions sidebar, and focus returns to the shared composer
/// after Esc closes the palette.
/// </summary>
public sealed class ShellOwnerReproScenarioTests : CellForgePtyScenarioBase
{
    [Test]
    [Arguments(80, 24)]
    [Arguments(108, 34)]
    [Arguments(140, 40)]
    [Timeout(150_000)]
    public async Task Welcome_CtrlP_Panels_Diagnostics_Enter_CtrlP(int cols, int rows)
    {
        await StartAppAsync(cols, rows).ConfigureAwait(false);
        _ = await WaitForScreenAsync(
            l => l.Any(x => x.Contains("Ask anything...", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(15)).ConfigureAwait(false);

        // Ctrl+P opens the workspace/app palette; filter down to "Panels".
        Session.SendKey("\x10");
        _ = await WaitForScreenAsync(
            l => l.Any(x => x.Contains("Toggle sidebar", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        Session.SendKey("panels");
        _ = await WaitForScreenAsync(
            l => !l.Any(x => x.Contains("Toggle sidebar", StringComparison.Ordinal))
                && l.Any(x => x.Contains("list panels", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        Session.SendKey("\r");

        // Panels picker frame: the row detail (not a sidebar panel title)
        // proves the picker is open.
        _ = await WaitForScreenAsync(
            l => l.Any(x => x.Contains("todo-list ·", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        Session.SendKey("diagnostics");
        _ = await WaitForScreenAsync(
            l => l.Any(x => x.Contains("diagnostics ·", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        Session.SendKey("\r");

        string[] afterOpen = await WaitForScreenAsync(
            l => l.Any(x => x.Contains("No diagnostics reported.", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(15)).ConfigureAwait(false);

        if (cols < 100)
        {
            await Assert.That(afterOpen.Any(x => x.Contains("Sessions", StringComparison.Ordinal))).IsTrue()
                .Because($"80×24 collapses the sidebar to header buttons; screen:\n{ScreenText}");
        }
        else
        {
            await Assert.That(afterOpen.Any(x => x.Contains("+ New session", StringComparison.Ordinal))).IsFalse()
                .Because($"welcome hides the sessions sidebar at {cols}×{rows}; screen:\n{ScreenText}");
        }

        if (cols >= 140)
        {
            // 140 has room for sidebar + chat + right dock, so Welcome stays in
            // the chat column rather than parking.
            await Assert.That(afterOpen.Any(x => x.Contains("Ask anything...", StringComparison.Ordinal))).IsTrue()
                .Because($"140×40 docks Diagnostics beside the chat; screen:\n{ScreenText}");
        }

        // Ctrl+P again → Esc closes the palette and returns focus to the
        // composer: typing lands in the shared draft.
        Session.SendKey("\x10");
        _ = await WaitForScreenAsync(
            l => l.Any(x => x.Contains("Toggle sidebar", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        Session.SendKey("\x1b");
        _ = await WaitForScreenAsync(
            l => !l.Any(x => x.Contains("Toggle sidebar", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        Session.SendKey("focus-ok");
        _ = await WaitForScreenAsync(
            l => l.Any(x => x.Contains("focus-ok", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(10)).ConfigureAwait(false);
    }

    [Test]
    [Arguments(108, 34)]
    [Arguments(140, 40)]
    [Timeout(150_000)]
    public async Task ToolsAndTerminal_OpenFromPalette_AndEscapeReturnsToComposer(int cols, int rows)
    {
        await StartAppAsync(cols, rows).ConfigureAwait(false);
        _ = await WaitForScreenAsync(
            l => l.Any(x => x.Contains("Ask anything...", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(15)).ConfigureAwait(false);

        // Open Tools from the palette row list.
        Session.SendKey("\x10");
        _ = await WaitForScreenAsync(
            l => l.Any(x => x.Contains("Toggle sidebar", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        Session.SendKey("panels");
        _ = await WaitForScreenAsync(
            l => !l.Any(x => x.Contains("Toggle sidebar", StringComparison.Ordinal))
                && l.Any(x => x.Contains("list panels", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        Session.SendKey("\r");
        _ = await WaitForScreenAsync(
            l => l.Any(x => x.Contains("todo-list ·", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        Session.SendKey("tools");
        _ = await WaitForScreenAsync(
            l => l.Any(x => x.Contains("tools ·", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        Session.SendKey("\r");
        _ = await WaitForScreenAsync(
            l => l.Any(x => x.Contains("No tool calls yet.", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(15)).ConfigureAwait(false);

        // Switch to Terminal through the palette.
        Session.SendKey("\x10");
        _ = await WaitForScreenAsync(
            l => l.Any(x => x.Contains("Toggle sidebar", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        Session.SendKey("panels");
        _ = await WaitForScreenAsync(
            l => !l.Any(x => x.Contains("Toggle sidebar", StringComparison.Ordinal))
                && l.Any(x => x.Contains("list panels", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        Session.SendKey("\r");
        _ = await WaitForScreenAsync(
            l => l.Any(x => x.Contains("todo-list ·", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        Session.SendKey("terminal");
        _ = await WaitForScreenAsync(
            l => l.Any(x => x.Contains("terminal ·", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        Session.SendKey("\r");
        _ = await WaitForScreenAsync(
            l => l.Any(x => x.Contains("No live terminal session.", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(15)).ConfigureAwait(false);

        // Esc closes the panel and returns focus to the composer.
        Session.SendKey("\x1b");
        _ = await WaitForScreenAsync(
            l => !l.Any(x => x.Contains("No live terminal session.", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        Session.SendKey("focus-ok");
        _ = await WaitForScreenAsync(
            l => l.Any(x => x.Contains("focus-ok", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(10)).ConfigureAwait(false);
    }
}
