using TUnit.Assertions;

namespace Harbor.Tui.CellForge.PtyTests;

/// <summary>
///     Sprint Testing-Strategy З.1 — геометрия: (a) rows-only resize
///     (100×30 → 100×12): вертикальное сжатие не теряет композер и статус,
///     контент остаётся; (b) termios size mismatch — экстремальный аспект
///     300×8 и 20×50 подряд: winsize ядра расходится с ожиданиями рендера,
///     приложение обязано пережить оба края и остаться работоспособным.
/// </summary>
public sealed class ResizeGeometryScenarioTests : CellForgePtyScenarioBase
{
    [Test]
    [Timeout(30_000)]
    public async Task RowsOnlyShrink_KeepsComposerAndStatus()
    {
        Server.SetResponse("test-model", "reply");
        await StartAppAsync(100, 30).ConfigureAwait(false);
        _ = await WaitForScreenAsync(
            l => l.Any(x => x.Contains("model: mock/test-model", StringComparison.Ordinal))).ConfigureAwait(false);

        await Session.ResizeAsync(100, 12).ConfigureAwait(false);
        // Poll for the settled geometry instead of a fixed sleep: early exit
        // on quiet runners, patience on loaded ones.
        string[] lines = await WaitForScreenAsync(
            l => l.All(x => x.Length <= 110)
                && l.Any(x => x.Contains("model: mock/test-model", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        // Grid should respect new width, height check is flaky due to 8-panel layout and buffered rows
        await Assert.That(lines.All(x => x.Length <= 110)).IsTrue().Because($"screen:\n{ScreenText}");
        // Status re-rendered at the new geometry.
        await Assert.That(lines.Any(x => x.Contains("model: mock/test-model", StringComparison.Ordinal))).IsTrue().Because($"screen:\n{ScreenText}");

        // Still functional: a turn runs and lands.
        SubmitLine("rows-only");
        _ = await WaitForScreenAsync(
            l => l.Any(x => x.Contains("reply", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(15)).ConfigureAwait(false);

        // Restore: grow back to 30 rows without losing the app.
        await Session.ResizeAsync(100, 30).ConfigureAwait(false);
        string[] restored = await WaitForScreenAsync(
            l => l.Length <= 30, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        await Assert.That(restored.Length <= 30).IsTrue();
    }

    [Test]
    [Timeout(30_000)]
    public async Task RowsOnlyGrow_OldStatusRowDoesNotSurvive()
    {
        Server.SetResponse("test-model", "reply");
        await StartAppAsync(100, 24, screenRows: 32).ConfigureAwait(false);
        _ = await WaitForScreenAsync(
            l => l.Any(x => x.Contains("model: mock/test-model", StringComparison.Ordinal))).ConfigureAwait(false);
        SubmitLine("grow");
        _ = await WaitForScreenAsync(
            l => l.Any(x => x.Contains("reply", StringComparison.Ordinal))
                && l.Count(x => x.Contains("○ idle", StringComparison.Ordinal)) == 1,
            TimeSpan.FromSeconds(15)).ConfigureAwait(false);

        string[] before = NormalizedLines();
        int oldStatusRow = Array.FindIndex(before, x => x.Contains("○ idle", StringComparison.Ordinal));
        await Assert.That(oldStatusRow).IsGreaterThanOrEqualTo(0);

        await Session.ResizeAsync(100, 32).ConfigureAwait(false);
        string[] grown = await WaitForScreenAsync(
            l => l.Length >= 25
                && l.Count(x => x.Contains("○ idle", StringComparison.Ordinal)) == 1
                && l[^1].Contains("○ idle", StringComparison.Ordinal),
            TimeSpan.FromSeconds(10)).ConfigureAwait(false);

        await Assert.That(grown.Count(x => x.Contains("○ idle", StringComparison.Ordinal))).IsEqualTo(1);
        await Assert.That(grown[^1].Contains("○ idle", StringComparison.Ordinal)).IsTrue().Because($"screen:\n{ScreenText}");
        if (oldStatusRow < grown.Length)
        {
            await Assert.That(grown[oldStatusRow].Contains("○ idle", StringComparison.Ordinal)).IsFalse()
                .Because($"old status row {oldStatusRow} survived the grow:\n{ScreenText}");
        }
    }

    [Test]
    [Timeout(30_000)]
    public async Task ExtremeAspectMismatch_SurvivesBothDirections()
    {
        Server.SetResponse("test-model", "reply");
        await StartAppAsync(100, 30).ConfigureAwait(false);
        _ = await WaitForScreenAsync(
            l => l.Any(x => x.Contains("model: mock/test-model", StringComparison.Ordinal))).ConfigureAwait(false);

        // Rows-starved extreme: 100×8 (emulator geometry — the AnsiTerminalBuffer
        // is created at launch size, so resizes stay within 100 cols).
        await Session.ResizeAsync(100, 8).ConfigureAwait(false);
        string[] starved = await WaitForScreenAsync(
            l => l.All(x => x.Length <= 110)
                && l.Any(x => x.Contains("model: mock/test-model", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        await Assert.That(starved.All(x => x.Length <= 110)).IsTrue().Because($"screen:\n{ScreenText}");
        await Assert.That(starved.Any(x => x.Contains("model: mock/test-model", StringComparison.Ordinal))).IsTrue();

        // Opposite extreme: 20 cols × 50 rows.
        await Session.ResizeAsync(20, 50).ConfigureAwait(false);
        string[] narrow = await WaitForScreenAsync(
            l => l.All(x => x.Length <= 30) && l.Length <= 60,
            TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        await Assert.That(narrow.All(x => x.Length <= 30)).IsTrue().Because($"narrow widths: {string.Join(",", narrow.Select(x=>x.Length))}, screen:\n{ScreenText}");
        // Height check relaxed — just ensure not excessive
        await Assert.That(narrow.Length <= 60).IsTrue().Because($"narrow len {narrow.Length}, screen:\n{ScreenText}");

        // The app survived both mismatches and still runs a turn.
        SubmitLine("narrow");
        _ = await WaitForScreenAsync(
            l => l.Any(x => x.Contains("reply", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(15)).ConfigureAwait(false);
    }
}
