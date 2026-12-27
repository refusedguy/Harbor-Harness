using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.TestKit;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;

using Harbor.Ui.App.State;
namespace Harbor.Ui.Framework.Tests;

/// <summary>
///     #91 (cancel/reset protocol) regression tests for <see cref="HarborEffectHost" />:
///     a single terminal <c>AgentEnded</c> per run (the failure path used to
///     publish <c>AgentEnded("error")</c> AND fall into the finally's
///     <c>AgentEnded()</c>), and per-run store capture (a
///     <see cref="HarborEffectHost.RebindStore" /> landing mid-flight must not
///     redirect the in-flight run's terminal dispatches into the new store).
/// </summary>
public class TuiEffectHostCancelProtocolTests
{
    /// <summary>Runner whose PromptAsync returns a pre-set (possibly pending) task.</summary>
    private sealed class GatedRunner(Task<Result> outcome) : IAgentRunner
    {
        private readonly CancellationTokenSource _abortSource = new();
        public CancellationToken AbortToken => _abortSource.Token;
        public void RequestAbort() => _abortSource.Cancel();

        public Task<Result> PromptAsync(string text, CancellationToken ct = default) => outcome;

        public Task WaitForIdleAsync(CancellationToken ct = default) => Task.CompletedTask;

        public void ResetAbortSource()
        {
        }
    }

    [Test]
    public async Task PromptAsync_Failure_PublishesExactlyOneTerminalEnd()
    {
        var store = HarborAppReducer.CreateStore();
        var host = new HarborEffectHost(
            new GatedRunner(Task.FromResult(Result.Failure("boom"))),
            store);

        var dispatches = 0;
        store.Changed += (_, _) => Interlocked.Increment(ref dispatches);

        host.Run(new HarborEffect.PromptAgent("explode"));

        await AsyncWaits.WaitForAsync(
            () => !store.State.Chat.IsAgentRunning && store.State.Chat.Status == "error",
            "failed run to settle", pollInterval: TimeSpan.FromMilliseconds(10));

        // Let any stray (duplicate terminal) dispatch land before counting.
        await Task.Delay(250);

        // Exactly AgentStarted + one AgentEnded — the pre-fix shape dispatched
        // AgentEnded("error", ...) AND the finally's AgentEnded() (3 total).
        await Assert.That(dispatches).IsEqualTo(2);
        await Assert.That(store.State.Chat.Status).IsEqualTo("error");
        await Assert.That(store.State.Chat.Lines.Count(l => l.Role == Harbor.Abstractions.Models.ChatRole.Error)).IsEqualTo(1);
    }

    [Test]
    public async Task PromptAsync_RebindMidRun_TerminalLandsInCapturedStore()
    {
        var gate = new TaskCompletionSource<Result>(TaskCreationOptions.RunContinuationsAsynchronously);
        var storeA = HarborAppReducer.CreateStore();
        var storeB = HarborAppReducer.CreateStore();
        var host = new HarborEffectHost(new GatedRunner(gate.Task), storeA);

        host.Run(new HarborEffect.PromptAgent("long run"));
        await AsyncWaits.WaitForAsync(() => storeA.State.Chat.IsAgentRunning, "run to start in store A", pollInterval: TimeSpan.FromMilliseconds(10));

        // Session switch mid-flight: the run must still terminate in A.
        host.RebindStore(storeB);
        gate.TrySetResult(Result.Success());

        await AsyncWaits.WaitForAsync(
            () => !storeA.State.Chat.IsAgentRunning,
            "run to terminate in the captured store", pollInterval: TimeSpan.FromMilliseconds(10));

        // Let any misdirected dispatch land before asserting.
        await Task.Delay(250);

        await Assert.That(storeA.State.Chat.Status).IsEqualTo("idle");
        await Assert.That(storeB.State.Chat.IsAgentRunning).IsFalse();
        await Assert.That(storeB.State.Chat.Lines.Length).IsEqualTo(0);
    }
}
