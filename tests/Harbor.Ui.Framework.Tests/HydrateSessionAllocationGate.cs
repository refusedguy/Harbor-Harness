using System.Collections.Immutable;
using Harbor.Abstractions.Models;
using TUnit.Core;

using Harbor.Ui.App.State;
namespace Harbor.Ui.Framework.Tests;

/// <summary>
///     F1: HydrateSession must rebuild the transcript in one linear pass.
///     Replaying through AddLine copied the accumulated ImmutableArray once per
///     line (O(n^2)); the builder path copies once.
/// </summary>
[NotInParallel("alloc-tripwire")]
public class HydrateSessionAllocationGate
{
    private const int LineCount = 10_000;

    [Test]
    public async Task HydrateSession_TenThousandLines_AllocatesLinearlyAndPreservesShape()
    {
        if (!OperatingSystem.IsLinux())
        {
            Skip.Test("Tripwire is Linux-only: GC accounting varies across OS runtimes.");
            return;
        }

        var source = ImmutableArray.CreateBuilder<ChatLine>(LineCount);
        for (int i = 0; i < LineCount; i++)
        {
            source.Add(new ChatLine(
                i % 2 == 0 ? ChatRole.User : ChatRole.Assistant,
                $"line-{i}",
                i % 5 == 0 ? $"tc-{i}" : null,
                MessageId: $"m-{i}",
                TimestampUtc: DateTime.UnixEpoch.AddSeconds(i)));
        }

        var lines = source.MoveToImmutable();
        var state = new HarborUiState();
        var message = new HarborAppMsg.HydrateSession(
            "model-x", "provider-y", "code", lines, SessionStatus.Working, ScrollOffset: 4);

        for (int i = 0; i < 3; i++)
            _ = HarborChatReducer.Update(state, message);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        long before = GC.GetAllocatedBytesForCurrentThread();
        HarborUiState hydrated = HarborChatReducer.Update(state, message).State;
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        TestContext.Current?.Output.WriteLine(
            $"hydrate-session-alloc: {allocated} B for {LineCount} lines (budget {8L * 1024 * 1024} B)");

        await Assert.That(allocated).IsGreaterThan(0L);
        await Assert.That(allocated).IsLessThanOrEqualTo(8L * 1024 * 1024)
            .Because("hydration rebuilds the array once instead of copying it per line");

        await Assert.That(hydrated.Chat.Lines.Length).IsEqualTo(LineCount);
        await Assert.That(hydrated.Chat.Model).IsEqualTo("model-x");
        await Assert.That(hydrated.Chat.Provider).IsEqualTo("provider-y");
        await Assert.That(hydrated.Chat.AgentName).IsEqualTo("code");
        await Assert.That(hydrated.Chat.SessionStatus).IsEqualTo(SessionStatus.Working);
        await Assert.That(hydrated.Ui.ScrollOffset).IsEqualTo(4);

        for (int i = 0; i < LineCount; i += 997)
        {
            ChatLine line = hydrated.Chat.Lines[i];
            await Assert.That(line.Role).IsEqualTo(i % 2 == 0 ? ChatRole.User : ChatRole.Assistant);
            await Assert.That(line.Text).IsEqualTo($"line-{i}");
            await Assert.That(line.ToolCallId).IsEqualTo(i % 5 == 0 ? $"tc-{i}" : null);
            await Assert.That(line.MessageId).IsNull()
                .Because("hydration has always rebuilt ChatLines from role/text/toolCallId only");
            await Assert.That(line.TimestampUtc).IsEqualTo(default(DateTime));
        }
    }
}
