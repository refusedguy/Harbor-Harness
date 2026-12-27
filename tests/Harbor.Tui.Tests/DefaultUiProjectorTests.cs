using System.Collections.Immutable;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using Harbor.Abstractions.Models;
using Harbor.Ui.App.Projection;

using Harbor.Ui.App.State;
using Harbor.Ui.Framework.State;
namespace Harbor.Tui.Tests;

public class DefaultUiProjectorTests
{
    private readonly DefaultUiProjector _projector = new();

    [Test]
    public async Task Project_BootState_HeaderHasEmptyModelProvider()
    {
        var state = new HarborUiState();
        var screen = _projector.Project(state);

        await Assert.That(screen.Header.Model).IsEqualTo(string.Empty);
        await Assert.That(screen.Header.Provider).IsEqualTo(string.Empty);
        await Assert.That(screen.Header.AgentName).IsEqualTo(string.Empty);
        await Assert.That(screen.Header.IsAgentRunning).IsFalse();
        await Assert.That(screen.Header.IsStreaming).IsFalse();
    }

    [Test]
    public async Task Project_BootState_TranscriptIsEmpty()
    {
        var state = new HarborUiState();
        var screen = _projector.Project(state);

        await Assert.That(screen.Transcript.Blocks).IsEmpty();
        await Assert.That(screen.Transcript.StreamingBlockId).IsNull();
    }

    [Test]
    public async Task Project_FocusModeInput_FocusIsInput()
    {
        var state = new HarborUiState { Ui = FrameworkUiState.Empty,
        Workspace = HarborWorkspaceState.Empty with { Focus = FocusMode.Input } };
        var screen = _projector.Project(state);

        await Assert.That(screen.Focus).IsEqualTo(FocusMode.Input);
    }

    [Test]
    public async Task Project_FocusModePanel_FocusIsPanel()
    {
        var state = new HarborUiState
        {
            Ui = FrameworkUiState.Empty with {
                FocusedPanelId = "help"
            },
            Workspace = HarborWorkspaceState.Empty with {
                Focus = FocusMode.Panel
            }
        };
        var screen = _projector.Project(state);

        await Assert.That(screen.Focus).IsEqualTo(FocusMode.Panel);
    }

    [Test]
    public async Task Project_StreamingState_HasStreamingBlock()
    {
        var state = new HarborUiState
        {
            Chat = ChatDomainState.Empty with
            {
                IsStreaming = true,
                Active = new ActiveMessage("streaming text", string.Empty)
            }
        };
        var screen = _projector.Project(state);

        await Assert.That(screen.Transcript.StreamingBlockId).IsNotNull();
        await Assert.That(screen.Transcript.Blocks.Any(b => b is UiMessageBlock mb && mb.Phase == MessageRenderPhase.Streaming)).IsTrue();
    }

    [Test]
    public async Task Project_ToolCallAndResult_BothInBlocks()
    {
        var state = new HarborUiState()
            .AddLine(ChatRole.Tool, "→ read  /tmp/file.txt")
            .AddLine(ChatRole.ToolResult, "✓ file contents here");
        var screen = _projector.Project(state);

        var toolBlocks = screen.Transcript.Blocks.OfType<UiMessageBlock>().Where(b => b.Role is ChatRole.Tool or ChatRole.ToolResult).ToList();
        await Assert.That(toolBlocks).Count().IsEqualTo(2);
    }

    [Test]
    public async Task Project_EmptyTranscript_HasEmptyBlocks()
    {
        var state = new HarborUiState();
        var screen = _projector.Project(state);

        await Assert.That(screen.Transcript.Blocks).IsEmpty();
    }

    [Test]
    public async Task Project_StatusBar_HasProviderModelSegment()
    {
        var state = new HarborUiState
        {
            Chat = ChatDomainState.Empty with
            {
                Model = "anthropic/claude-opus-4",
                Provider = "anthropic"
            }
        };
        var screen = _projector.Project(state);

        // #568: `UiStatusSegment` is a readonly record struct, so the row is
        // found by "is there one", not by a null check — `FirstOrDefault` over
        // a struct returns a value, and the default segment has no text.
        bool found = screen.StatusBar.Segments.Any(s => s.Text.Contains("anthropic"));
        await Assert.That(found).IsTrue();
    }

    [Test]
    public async Task Project_InputEnabled_WhenAgentNotRunning()
    {
        var state = new HarborUiState();
        var screen = _projector.Project(state);

        await Assert.That(screen.Input.IsEnabled).IsTrue();
    }

    [Test]
    public async Task Project_InputDisabled_WhenAgentRunning()
    {
        var state = new HarborUiState { Chat = ChatDomainState.Empty with { IsAgentRunning = true } };
        var screen = _projector.Project(state);

        await Assert.That(screen.Input.IsEnabled).IsFalse();
    }

    [Test]
    public async Task Project_StateRevision_IsNonEmpty()
    {
        var state = new HarborUiState();
        var screen = _projector.Project(state);

        await Assert.That(screen.StateRevision.ToString()).IsNotEmpty();
    }

    [Test]
    public async Task Project_StateRevision_TracksStreamingTextAndThinkLengths()
    {
        var state = new HarborUiState
        {
            Chat = ChatDomainState.Empty with
            {
                IsStreaming = true,
                Active = new ActiveMessage("abcd", "xy"),
                PendingStreamText = ChunkedBuffer.Empty.Append("pq"),
                PendingStreamThink = ChunkedBuffer.Empty.Append("z")
            }
        };

        var screen = _projector.Project(state);

        await Assert.That(screen.StateRevision.LinesLength).IsEqualTo(0);
        await Assert.That(screen.StateRevision.IsStreaming).IsTrue();
        await Assert.That(screen.StateRevision.TextLength).IsEqualTo(6);
        await Assert.That(screen.StateRevision.ThinkLength).IsEqualTo(3);
    }

    [Test]
    public async Task Project_UserMessage_HasRoleUserSpan()
    {
        var state = new HarborUiState().AddLine(ChatRole.User, "hello world");
        var screen = _projector.Project(state);

        var msgBlock = screen.Transcript.Blocks.OfType<UiMessageBlock>().First();
        await Assert.That(msgBlock.Role).IsEqualTo(ChatRole.User);
        await Assert.That(msgBlock.Spans).Count().IsEqualTo(1);
    }
}