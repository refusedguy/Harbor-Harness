using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.TestKit;
using Harbor.Ui.App.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

using Harbor.Ui.App.State;
namespace Harbor.Ui.Framework.Tests;

/// <summary>
///     Cache accounting reaches the UI snapshot and the token-usage view-model:
///     cache read/write totals and the hit rate derived from them.
/// </summary>
public class CacheAccountingTests
{
    private static HarborUiState Stats(SessionMetadata metadata) =>
        HarborChatReducer.Update(
            new HarborUiState(),
            new HarborAppMsg.Agent(TestEvents.SessionStats("s1", metadata))).State;

    [Test]
    public async Task SessionStats_CopiesCacheTokensAndComputesHitRate()
    {
        HarborUiState state = Stats(new SessionMetadata(
            Cost: 0.01m,
            TokensInput: 400,
            TokensOutput: 100,
            TokensReasoning: 0,
            TokensCacheRead: 600,
            TokensCacheWrite: 0,
            MessageCount: 1,
            TimeCompacting: null));

        await Assert.That(state.Chat.Cost.TokensCacheRead).IsEqualTo(600);
        await Assert.That(state.Chat.Cost.TokensCacheWrite).IsEqualTo(0);
        await Assert.That(state.Chat.Cost.TotalPromptTokens).IsEqualTo(1000);
        await Assert.That(state.Chat.Cost.CacheHitRate).IsEqualTo(0.6);
    }

    [Test]
    public async Task StepFinish_ContextTokensIncludeCacheReadAndWrite()
    {
        var partial = AssistantMessage.Empty("s", "m");
        HarborUiState state = HarborChatReducer.Update(
            new HarborUiState(),
            new HarborAppMsg.Agent(TestEvents.MessageStart(partial))).State;
        state = HarborChatReducer.Update(
            state,
            new HarborAppMsg.Agent(TestEvents.StepFinishUpdate(
                usage: new Usage(400, 100, CacheReadTokens: 600, CacheWriteTokens: 100),
                partial: partial))).State;

        await Assert.That(state.Chat.Cost.ContextTokens).IsEqualTo(1100);
        await Assert.That(state.Chat.Cost.TokensIn).IsEqualTo(0)
            .Because("a step finish reports request size, not the bill");
    }

    [Test]
    public async Task TokenUsageViewModel_ExposesCacheTokensAndHitRate()
    {
        var vm = new TokenUsageViewModel(NullLogger<TokenUsageViewModel>.Instance);
        var state = new HarborUiState
        {
            Chat = ChatDomainState.Empty with
            {
                Cost = new CostSnapshot(
                    400, 100, 0.01m,
                    IsCostUnpriced: false,
                    ContextTokens: 1100,
                    TokensCacheRead: 600,
                    TokensCacheWrite: 100)
            }
        };

        vm.RecordUsage(state);

        await Assert.That(vm.TotalTokensCacheRead).IsEqualTo(600);
        await Assert.That(vm.TotalTokensCacheWrite).IsEqualTo(100);
        await Assert.That(vm.CacheHitRate).IsEqualTo(600d / 1100d);
        await Assert.That(vm.CacheHitRateText).IsEqualTo("54.5%");

        vm.Reset();
        await Assert.That(vm.TotalTokensCacheRead).IsEqualTo(0);
        await Assert.That(vm.TotalTokensCacheWrite).IsEqualTo(0);
        await Assert.That(vm.CacheHitRate).IsEqualTo(0d);
    }
}
