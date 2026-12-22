using TUnit.Assertions;

namespace Harbor.Tui.CellForge.PtyTests;

/// <summary>
///     Sprint Testing-Strategy З.1 — Resize mid-stream: TIOCSWINSZ shrink
///     100→76 КОЛОНКАМИ ВО ВРЕМЯ активного стрима ответа. Контракт: стрим
///     доигрывает до конца; длинный ответ по [UX2] #262 оседает свернутым,
///     полный текст появляется на эмулированной сетке после раскрытия
///     универсальным жестом Enter, ни одна строка не выходит за новую ширину,
///     статус возвращается в idle (ход не потерян и не «завис»).
/// </summary>
public sealed class ResizeMidStreamScenarioTests : CellForgePtyScenarioBase
{
    [Test]
    [Timeout(45_000)]
    public async Task Resize_MidStream_CompletesWithinNewBounds()
    {
        // ~800 chars at the mock's 4-chars/10ms cadence ≈ 2 s of streaming:
        // enough headroom to resize in the middle of the run, and a fifth of
        // the ~10 s the default 50 ms cadence cost. The mock's cadence IS this
        // scenario's clock (#1789).
        Server.SetChunkDelay(TimeSpan.FromMilliseconds(10));
        Server.SetResponse("test-model", "RESIZE-" + new string('m', 780) + "-DONE");
        await StartAppAsync(100, 30).ConfigureAwait(false);
        _ = await WaitForScreenAsync(
            l => l.Any(x => x.Contains("model: mock/test-model", StringComparison.Ordinal))).ConfigureAwait(false);

        int requestsBefore = Server.ReceivedRequests.Count;
        SubmitLine("stream-and-shrink");
        bool running = await Session.WaitForOutputAsync(
            _ => Server.ReceivedRequests.Count > requestsBefore,
            TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        await Assert.That(running).IsTrue();

        // Shrink WHILE the turn is streaming.
        await Session.ResizeAsync(76, 30).ConfigureAwait(false);

        // [UX2] #262: the long answer settles collapsed, so wait for the turn
        // to really start (bridge-processed Running — the composer "…"
        // shows earlier while the status still reports startup idle) and
        // then for idle, and only then expand it with the unified gesture
        // before asserting full text. Without the Running gate the idle
        // predicate matches the startup status and Enter lands mid-stream,
        // toggling the user block while the answer finalizes collapsed.
        _ = await WaitForScreenAsync(
            l => l.Any(x => x.Contains("running", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(15)).ConfigureAwait(false);
        _ = await WaitForScreenAsync(
            l => l.Any(x => x.Contains("idle", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(20)).ConfigureAwait(false);
        Session.SendKey("\r");
        _ = await WaitForScreenAsync(
            l => l.Any(x => x.Contains("DONE", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(20)).ConfigureAwait(false);
        _ = await WaitForScreenAsync(
            l => l.Any(x => x.Contains("DONE", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        string[] settled = NormalizedLines();

        // No line exceeds the new width; the streamed payload survived intact.
        await Assert.That(settled.All(x => x.Length <= 76)).IsTrue();
        await Assert.That(settled.Any(x => x.Contains("RESIZE-", StringComparison.Ordinal))).IsTrue();
        await Assert.That(settled.Any(x => x.Contains("DONE", StringComparison.Ordinal))).IsTrue();

        // Turn finished: the app returned to idle (prompt accepts new input).
        Server.SetResponse("test-model", "AFTER-RESIZE-OK");
        SubmitLine("after");
        _ = await WaitForScreenAsync(
            l => l.Any(x => x.Contains("AFTER-RESIZE-OK", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(15)).ConfigureAwait(false);
    }
}
