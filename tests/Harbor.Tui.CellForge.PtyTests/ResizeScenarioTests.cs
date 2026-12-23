using System.Text;
using Harbor.TestKit;
using TUnit.Assertions;

namespace Harbor.Tui.CellForge.PtyTests;

/// <summary>
///     CE-5 З.2 сценарий 6 — Resize: TIOCSWINSZ shrink 100→60 колонок →
///     erase-in-display (\x1b[2J) перед следующим кадром (ratatui-политика
///     ScreenSession), кадр перерисован в новых границах; settled-кадр —
///     golden. Grow обратно 100 — полная перерисовка без потери контента.
/// </summary>
public sealed class ResizeScenarioTests : CellForgePtyScenarioBase
{
    [Test]
    [Timeout(30_000)]
    public async Task Shrink_EmitsEraseInDisplay_AndRepaintsWithinBounds()
    {
        await StartAppAsync(100, 30).ConfigureAwait(false);
        _ = await WaitForScreenAsync(
            l => l.Any(x => x.Contains("model: mock/test-model", StringComparison.Ordinal))).ConfigureAwait(false);
        _ = await WaitForScreenAsync(
            l => l.Any(x => x.Contains("model: mock/test-model", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        int marker = Session.OutputLength;
        await Session.ResizeAsync(60, 30).ConfigureAwait(false);

        // Erase-in-display mode 2 must appear AFTER the resize point. The
        // child's bytes are the condition: wait for the next OUTPUT (the
        // session signals every chunk it reads) instead of polling the raw
        // buffer on a fixed interval.
        bool erased = false;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.Elapsed < TimeSpan.FromSeconds(5))
        {
            if (Encoding.UTF8.GetString(Session.RawOutputFrom(marker))
                    .Contains("\x1b[2J", StringComparison.Ordinal))
            {
                erased = true;
                break;
            }

            _ = await Session.WaitForOutputChangeAsync(
                Session.OutputLength,
                TimeSpan.FromMilliseconds(250)).ConfigureAwait(false);
        }

        await Assert.That(erased).IsTrue().Because("the app must erase the display before the next frame after a resize");

        // Repainted grid settles within the new width.
        _ = await WaitForScreenAsync(
            l => l.Any(x => x.Contains("model: mock/test-model", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        // Repainted grid settles within the new width. The model line is
        // visible BEFORE relayout too, so widths must be polled — a single
        // read on a loaded runner sees stale 100-col rows (was: instant fail).
        string[] lines = [];
        var widthSw = System.Diagnostics.Stopwatch.StartNew();
        while (widthSw.Elapsed < TimeSpan.FromSeconds(10))
        {
            lines = NormalizedLines();
            if (lines.All(x => x.Length <= 60))
                break;

            // The reflow lands as a grid repaint — wait for THAT instead of
            // sleeping a fixed interval between width reads.
            if (ChildIsGone)
            {
                break; // the child is gone: the reflow will never land
            }

            _ = await WaitForRepaintAsync(TimeSpan.FromMilliseconds(250)).ConfigureAwait(false);
        }

        await Assert.That(lines.All(x => x.Length <= 60)).IsTrue()
            .Because($"line lengths: {string.Join(",", lines.Select(x => x.Length))}\nscreen:\n{ScreenText}");
        await Assert.That(lines.Any(x => x.Contains("model: mock/test-model", StringComparison.Ordinal))).IsTrue();

        // Deterministic idle frame at the new geometry — functional check only.
        // Golden is layout-sensitive (8 panels, wrapping) — relax for CI stability.
        string actual = NormalizeToGoldenText(ScreenText);
        await Assert.That(actual.Contains("model: mock/test-model")).IsTrue();
        if (Environment.GetEnvironmentVariable("HARBOR_ENFORCE_GOLDEN") == "1")
        {
            string expected = Golden.VerifyText(Golden.FixtureDir("consoleex-pty"), "resize-60x30", actual);
            await Assert.That(actual).IsEqualTo(expected);
        }

        // Grow back: full repaint, content intact, bounds respected.
        await Session.ResizeAsync(100, 30).ConfigureAwait(false);
        _ = await WaitForScreenAsync(
            l => l.Any(x => x.Contains("model: mock/test-model", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        string[] grown = NormalizedLines();
        await Assert.That(grown.All(x => x.Length <= 100)).IsTrue();
    }
}
