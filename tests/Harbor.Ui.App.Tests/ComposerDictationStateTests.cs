using Harbor.Ui.App.Composer;

namespace Harbor.Ui.App.Tests;

/// <summary>ADR-088 S7: immutable dictation/voice state (moved from CellForge primitives).</summary>
public class ComposerDictationStateTests
{
    [Test]
    public async Task NewBuffer_IsIdleWithBaselineText()
    {
        DictationUiState buffer = DictationUiState.Idle("draft");

        await Assert.That(buffer.Status).IsEqualTo(DictationStatus.Idle);
        await Assert.That(buffer.StatusLabel).IsEqualTo("");
        await Assert.That(buffer.IsActive).IsFalse();
        await Assert.That(buffer.Text).IsEqualTo("draft");
        await Assert.That(buffer.CommitCount).IsEqualTo(0);
    }

    [Test]
    public async Task TryStart_CapturesBaselineAndShowsListening()
    {
        DictationUiState buffer = DictationUiState.Empty;
        string? rejection = "unset";

        bool started = buffer.TryStart("draft", agentStreaming: false, out DictationUiState next, out rejection);
        buffer = next;

        await Assert.That(started).IsTrue();
        await Assert.That(rejection).IsNull();
        await Assert.That(buffer.Status).IsEqualTo(DictationStatus.Listening);
        await Assert.That(buffer.StatusLabel).IsEqualTo("listening");
        await Assert.That(buffer.IsActive).IsTrue();
        await Assert.That(buffer.Baseline).IsEqualTo("draft");
        await Assert.That(buffer.Text).IsEqualTo("draft");
    }

    [Test]
    public async Task AcceptPartial_ReplacesPreviousPartialInsteadOfAppending()
    {
        DictationUiState buffer = DictationUiState.Empty;
        _ = buffer.TryStart("draft", agentStreaming: false, out buffer, out _);

        buffer = buffer.AcceptPartial("hello");
        await Assert.That(buffer.Text).IsEqualTo("draft hello");
        await Assert.That(buffer.Status).IsEqualTo(DictationStatus.Transcribing);
        await Assert.That(buffer.StatusLabel).IsEqualTo("transcribing");

        buffer = buffer.AcceptPartial("hello world");
        await Assert.That(buffer.Text).IsEqualTo("draft hello world");
    }

    [Test]
    public async Task AcceptPartial_WithEmptyBaseline_HasNoLeadingSpace()
    {
        DictationUiState buffer = DictationUiState.Empty;
        _ = buffer.TryStart("", agentStreaming: false, out buffer, out _);

        buffer = buffer.AcceptPartial("hello");

        await Assert.That(buffer.Text).IsEqualTo("hello");
    }

    [Test]
    public async Task AcceptFinal_CommitsExactlyOnceAndHidesIndicator()
    {
        DictationUiState buffer = DictationUiState.Empty;
        _ = buffer.TryStart("draft", agentStreaming: false, out buffer, out _);
        buffer = buffer.AcceptPartial("hello world");

        buffer = buffer.AcceptFinal("hello world");

        await Assert.That(buffer.Text).IsEqualTo("draft hello world");
        await Assert.That(buffer.Status).IsEqualTo(DictationStatus.Idle);
        await Assert.That(buffer.StatusLabel).IsEqualTo("");
        await Assert.That(buffer.IsActive).IsFalse();
        await Assert.That(buffer.CommitCount).IsEqualTo(1);

        DictationUiState afterCommit = buffer.AcceptFinal("ignored");
        await Assert.That(ReferenceEquals(afterCommit, buffer)).IsTrue();
        await Assert.That(afterCommit.Text).IsEqualTo("draft hello world");
        await Assert.That(afterCommit.CommitCount).IsEqualTo(1);
    }

    [Test]
    public async Task Cancel_RestoresPreDictationBufferWithoutCommitting()
    {
        DictationUiState buffer = DictationUiState.Idle("draft");
        _ = buffer.TryStart("draft", agentStreaming: false, out buffer, out _);
        buffer = buffer.AcceptPartial("discarded words");

        buffer = buffer.Cancel();

        await Assert.That(buffer.Text).IsEqualTo("draft");
        await Assert.That(buffer.Status).IsEqualTo(DictationStatus.Idle);
        await Assert.That(buffer.StatusLabel).IsEqualTo("");
        await Assert.That(buffer.CommitCount).IsEqualTo(0);
    }

    [Test]
    public async Task TryStart_WhileAgentStreaming_RefusesWithoutChangingState()
    {
        DictationUiState buffer = DictationUiState.Idle("draft");

        bool started = buffer.TryStart("draft", agentStreaming: true, out DictationUiState next, out string? rejection);

        await Assert.That(started).IsFalse();
        await Assert.That(ReferenceEquals(next, buffer)).IsTrue();
        await Assert.That(rejection).IsNotNull();
        await Assert.That(rejection!).Contains("streaming");
        await Assert.That(buffer.Status).IsEqualTo(DictationStatus.Idle);
        await Assert.That(buffer.Text).IsEqualTo("draft");
        await Assert.That(buffer.CommitCount).IsEqualTo(0);
    }

    [Test]
    public async Task TryStart_WhileActive_RefusesSecondSession()
    {
        DictationUiState buffer = DictationUiState.Idle("draft");
        _ = buffer.TryStart("draft", agentStreaming: false, out buffer, out _);
        buffer = buffer.AcceptPartial("first");

        bool started = buffer.TryStart("other", agentStreaming: false, out DictationUiState next, out string? rejection);

        await Assert.That(started).IsFalse();
        await Assert.That(ReferenceEquals(next, buffer)).IsTrue();
        await Assert.That(rejection).IsNotNull();
        await Assert.That(rejection!).Contains("already");
        await Assert.That(buffer.Text).IsEqualTo("draft first");
        await Assert.That(buffer.Baseline).IsEqualTo("draft");
    }

    [Test]
    public async Task Fail_ShowsErrorAndFallsBackToBaseline()
    {
        DictationUiState buffer = DictationUiState.Idle("draft");
        _ = buffer.TryStart("draft", agentStreaming: false, out buffer, out _);
        buffer = buffer.AcceptPartial("partial");

        buffer = buffer.Fail("no input device");

        await Assert.That(buffer.Status).IsEqualTo(DictationStatus.Error);
        await Assert.That(buffer.StatusLabel).IsEqualTo("error");
        await Assert.That(buffer.Error).IsEqualTo("no input device");
        await Assert.That(buffer.Text).IsEqualTo("draft");

        buffer = buffer.Cancel();

        await Assert.That(buffer.Status).IsEqualTo(DictationStatus.Idle);
        await Assert.That(buffer.Error).IsNull();
        await Assert.That(buffer.StatusLabel).IsEqualTo("");
    }

    [Test]
    public async Task UpdatesWhileIdle_AreNoOps()
    {
        DictationUiState buffer = DictationUiState.Idle("draft");

        await Assert.That(ReferenceEquals(buffer.AcceptPartial("ignored"), buffer)).IsTrue();
        await Assert.That(ReferenceEquals(buffer.AcceptFinal("ignored"), buffer)).IsTrue();
        await Assert.That(ReferenceEquals(buffer.Fail("ignored"), buffer)).IsTrue();
        await Assert.That(ReferenceEquals(buffer.Cancel(), buffer)).IsTrue();

        await Assert.That(buffer.Text).IsEqualTo("draft");
        await Assert.That(buffer.Status).IsEqualTo(DictationStatus.Idle);
        await Assert.That(buffer.Error).IsNull();
        await Assert.That(buffer.CommitCount).IsEqualTo(0);
    }

    [Test]
    public async Task NullInputs_AreTreatedAsEmpty()
    {
        DictationUiState buffer = DictationUiState.Idle(null);
        _ = buffer.TryStart(null, agentStreaming: false, out buffer, out _);
        buffer = buffer.AcceptPartial(null);

        await Assert.That(buffer.Text).IsEqualTo("");

        buffer = buffer.AcceptFinal(null);

        await Assert.That(buffer.Text).IsEqualTo("");
        await Assert.That(buffer.CommitCount).IsEqualTo(1);
    }
}
