using Harbor.Ui.App.Sessions;
using Harbor.Abstractions.Models;
using Harbor.TestKit;
using Harbor.Ui.Framework.Sessions;
using Harbor.Ui.Framework.State;
using TUnit.Core;

namespace Harbor.Ui.Framework.Tests;

/// <summary>
///     F11: a single-TextPart assistant message converts to a chat line without
///     the LINQ iterator and string.Join allocation the general path pays.
/// </summary>
[NotInParallel("alloc-tripwire")]
public class MessageToChatLineAllocationGate
{
    private const int Iterations = 1_000;

    [Test]
    public async Task MessageToChatLine_SingleTextPart_AvoidsStringBuilderAndLinq()
    {
        if (!OperatingSystem.IsLinux())
        {
            Skip.Test("Tripwire is Linux-only: GC accounting varies across OS runtimes.");
            return;
        }

        const string expected = "answer text";
        AssistantMessage message = TestMessages.Assistant(expected, id: "a1");

        for (int i = 0; i < 32; i++)
            _ = SessionFactory.MessageToChatLine(message);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < Iterations; i++)
        {
            (ChatRole role, string text) = SessionFactory.MessageToChatLine(message);
            if (role != ChatRole.Assistant || !string.Equals(text, expected, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("MessageToChatLine changed the single-part projection.");
            }
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        TestContext.Current?.Output.WriteLine(
            $"message-to-chat-line-alloc: {allocated} B over {Iterations} single-part calls");

        await Assert.That(allocated).IsLessThanOrEqualTo(8L * Iterations)
            .Because("the single TextPart fast path returns the existing string without LINQ or string.Join");
    }

    [Test]
    public async Task MessageToChatLine_MultiPartAndOtherRoles_KeepTheExistingProjection()
    {
        AssistantMessage multi = TestMessages.AssistantParts(
            [new TextPart("a"), new ThinkingPart("hidden"), new TextPart("b")], id: "a2");
        (ChatRole assistantRole, string assistantText) = SessionFactory.MessageToChatLine(multi);
        await Assert.That(assistantRole).IsEqualTo(ChatRole.Assistant);
        await Assert.That(assistantText).IsEqualTo("ab");

        UserMessage user = TestMessages.User("prompt", id: "u1");
        (ChatRole userRole, string userText) = SessionFactory.MessageToChatLine(user);
        await Assert.That(userRole).IsEqualTo(ChatRole.User);
        await Assert.That(userText).IsEqualTo("prompt");

        ToolResultMessage tool = TestMessages.ToolResult(
            [new ToolResultEntry("tc1", "read", "ok", false)], id: "t1");
        (ChatRole toolRole, string toolText) = SessionFactory.MessageToChatLine(tool);
        await Assert.That(toolRole).IsEqualTo(ChatRole.ToolResult);
        await Assert.That(toolText).IsEqualTo("[read] ok");
    }
}
