using Harbor.Abstractions.Speech;
using Harbor.Ui.App.Composer;
using Harbor.Ui.App.State;
using Harbor.Ui.Framework.State;
using TUnit.Assertions;
using TUnit.Core;

namespace Harbor.Ui.App.Tests;

/// <summary>
///     ADR-088 S7: composer/prompt state slice — pure reducer, shared-store
///     transitions, controller queue/history/vim/dictation behavior, session
///     prompt-history binding, submit classification and a secret sentinel.
/// </summary>
public sealed class ComposerStateTests
{
    private sealed class MockSpeechToText(string? finalOnStop = null) : ISpeechToText
    {
        private readonly TaskCompletionSource<bool> _ended =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Action<string>? _onPartial;
        private Action<string>? _onFinal;

        public bool IsAvailable => true;

        public Task StartAsync(
            Action<string> onPartial,
            Action<string> onFinal,
            CancellationToken cancellationToken = default)
        {
            _onPartial = onPartial;
            _onFinal = onFinal;
            cancellationToken.Register(Complete);
            return _ended.Task;
        }

        private void Complete()
        {
            if (finalOnStop is not null)
            {
                _onFinal?.Invoke(finalOnStop);
            }

            _ = _ended.TrySetResult(true);
        }

        public void Partial(string text) => _onPartial?.Invoke(text);

        public void Final(string text) => _onFinal?.Invoke(text);
    }

    private sealed class FakePromptHistoryStore : IPromptHistoryStore
    {
        private readonly Dictionary<string, List<string>> _sessions = new(StringComparer.Ordinal);

        public void Record(string sessionId, string? text)
        {
            string? trimmed = text?.Trim();
            if (string.IsNullOrEmpty(trimmed))
            {
                return;
            }

            if (!_sessions.TryGetValue(sessionId, out List<string>? list))
            {
                list = [];
                _sessions[sessionId] = list;
            }

            list.Add(trimmed);
        }

        public int Count(string sessionId) =>
            _sessions.TryGetValue(sessionId, out List<string>? list) ? list.Count : 0;

        public string? At(string sessionId, int indexFromNewest) =>
            _sessions.TryGetValue(sessionId, out List<string>? list)
                && (uint)indexFromNewest < (uint)list.Count
                ? list[list.Count - 1 - indexFromNewest]
                : null;
    }

    [Test]
    public async Task ComposerSlice_LivesInHarborUiState_AndFoldsThroughTheStore()
    {
        HarborUiStore store = HarborAppReducer.CreateStore();
        HarborEffect effect = store.Dispatch(new HarborAppMsg.Composer(new ComposerMsg.DraftChanged("hello", 5)));

        await Assert.That(effect).IsTypeOf<HarborEffect.None>();
        await Assert.That(store.State.Composer.Draft).IsEqualTo("hello");
        await Assert.That(store.State.Composer.Cursor).IsEqualTo(5);
        await Assert.That(store.State.Composer.Revision).IsEqualTo(1L);
        await Assert.That(store.State.Composer.IsEmpty).IsFalse();

        HarborUiState before = store.State;
        _ = store.Dispatch(new HarborAppMsg.Composer(new ComposerMsg.VimReset()));
        await Assert.That(store.State).IsSameReferenceAs(before)
            .Because("a no-op reducer fold must not bump the store revision or allocate a new snapshot");
    }

    [Test]
    public async Task History_RecallWalk_UpdatesDraftAndBuffer_PureThroughReducer()
    {
        var composer = new ComposerStateController();
        composer.InsertText("draft");
        composer.PushSubmitted("older");
        composer.PushSubmitted("newer");
        await Assert.That(composer.IsRecalling).IsFalse();

        await Assert.That(composer.TryRecallPrevious("draft", out var newest)).IsTrue();
        await Assert.That(newest).IsEqualTo("newer");
        await Assert.That(composer.Buffer.SnapshotText()).IsEqualTo("newer");
        await Assert.That(composer.State.Draft).IsEqualTo("newer");
        await Assert.That(composer.Buffer.Cursor).IsEqualTo(composer.Buffer.Length);
        await Assert.That(composer.IsRecalling).IsTrue();

        await Assert.That(composer.TryRecallPrevious(string.Empty, out var older)).IsTrue();
        await Assert.That(older).IsEqualTo("older");
        await Assert.That(composer.TryRecallPrevious(string.Empty, out _)).IsFalse();

        await Assert.That(composer.TryRecallNext(out var forward)).IsTrue();
        await Assert.That(forward).IsEqualTo("newer");
        await Assert.That(composer.TryRecallNext(out var restored)).IsTrue();
        await Assert.That(restored).IsEqualTo("draft");
        await Assert.That(composer.IsRecalling).IsFalse();
        await Assert.That(composer.Buffer.SnapshotText()).IsEqualTo("draft");
        await Assert.That(composer.TryRecallNext(out _)).IsFalse();
    }

    [Test]
    public async Task History_ClearAndSync_ReplaceTheRailAndClearWalk()
    {
        var composer = new ComposerStateController();
        composer.PushSubmitted("one");
        await Assert.That(composer.TryRecallPrevious("draft", out _)).IsTrue();

        composer.ClearHistory();
        await Assert.That(composer.History.Count).IsEqualTo(0);
        await Assert.That(composer.IsRecalling).IsFalse();

        composer.SyncHistory(["alpha", " beta ", "beta", string.Empty]);
        await Assert.That(composer.History.Count).IsEqualTo(2);
        await Assert.That(composer.History.Entries[0]).IsEqualTo("alpha");
        await Assert.That(composer.History.Entries[1]).IsEqualTo("beta");
    }

    [Test]
    public async Task Queue_ReducerPreservesOrderAndReferenceStability()
    {
        var composer = new ComposerStateController();
        composer.EnqueueQueued("  first  ");
        composer.EnqueueQueued(string.Empty);
        composer.EnqueueQueued("   ");

        await Assert.That(composer.QueuedCount).IsEqualTo(1);
        await Assert.That(composer.QueuedPrompts[0]).IsEqualTo("first");
        IReadOnlyList<string> snapshot = composer.QueuedPrompts;
        await Assert.That(ReferenceEquals(snapshot, composer.QueuedPrompts)).IsTrue();

        composer.EnqueueQueued("second");
        composer.EnqueueQueued("third");
        await Assert.That(composer.QueuedCounterText()).IsEqualTo("⏳ 3 queued");

        await Assert.That(composer.TryDequeueQueued(out var first)).IsTrue();
        await Assert.That(first).IsEqualTo("first");
        await Assert.That(composer.TryUndoQueued(out var undone)).IsTrue();
        await Assert.That(undone).IsEqualTo("third");
        await Assert.That(composer.TryRemoveQueuedAt(0, out var removed)).IsTrue();
        await Assert.That(removed).IsEqualTo("second");
        await Assert.That(composer.TryRemoveQueuedAt(5, out _)).IsFalse();
        await Assert.That(composer.ClearQueuedReturningLast(out var last)).IsFalse();
        await Assert.That(last).IsNull();

        composer.EnqueueQueued("old");
        composer.EnqueueQueued("new");
        await Assert.That(composer.ClearQueuedReturningLast(out last)).IsTrue();
        await Assert.That(last).IsEqualTo("new");
        await Assert.That(composer.QueuedCount).IsEqualTo(0);
        await Assert.That(composer.QueuedCounterText()).IsNull();
        await Assert.That(composer.TryUndoQueued(out _)).IsFalse();
    }

    [Test]
    public async Task VimState_LivesInComposerSlice_AndDisableResetsNormalMode()
    {
        var composer = new ComposerStateController();
        await Assert.That(composer.VimEnabled).IsFalse();
        await Assert.That(composer.VimNormalMode).IsFalse();

        composer.SetVimNormalMode(true);
        await Assert.That(composer.VimNormalMode).IsFalse()
            .Because("NORMAL mode only applies while the vim layer is enabled");

        composer.SetVimEnabled(true);
        composer.SetVimNormalMode(true);
        await Assert.That(composer.State.Vim).IsEqualTo(new ComposerVimState(true, true));

        composer.ResetVim();
        await Assert.That(composer.VimEnabled).IsTrue();
        await Assert.That(composer.VimNormalMode).IsFalse();

        composer.SetVimNormalMode(true);
        composer.SetVimEnabled(false);
        await Assert.That(composer.State.Vim).IsEqualTo(ComposerVimState.Default);
    }

    [Test]
    public async Task BusyAndDisabledChannels_MirrorIntoState()
    {
        var composer = new ComposerStateController();
        await Assert.That(composer.IsBusy).IsFalse();
        await Assert.That(composer.IsDisabled).IsFalse();

        composer.SetBusy(true);
        composer.SetDisabled(true);
        await Assert.That(composer.State.IsBusy).IsTrue();
        await Assert.That(composer.State.IsDisabled).IsTrue();

        composer.SetBusy(false);
        composer.SetDisabled(false);
        await Assert.That(composer.State.IsBusy).IsFalse();
        await Assert.That(composer.State.IsDisabled).IsFalse();
    }

    [Test]
    public async Task DictationToggle_ReducerEmitsStartAndStopEffects()
    {
        HarborUiStore store = HarborAppReducer.CreateStore();
        var composer = new ComposerStateController(store);
        composer.InsertText("draft");

        HarborEffect start = store.Dispatch(new HarborAppMsg.Composer(
            new ComposerMsg.DictationToggleRequested(false, composer.Buffer.SnapshotText())));
        await Assert.That(start).IsTypeOf<HarborEffect.StartDictation>();
        await Assert.That(store.State.Composer.Dictation.Status).IsEqualTo(DictationStatus.Listening);

        HarborEffect stop = store.Dispatch(new HarborAppMsg.Composer(
            new ComposerMsg.DictationToggleRequested(false, composer.Buffer.SnapshotText())));
        await Assert.That(stop).IsTypeOf<HarborEffect.StopDictation>();
    }

    [Test]
    public async Task Dictation_Controller_RunsSessionLifecycleThroughTheStore()
    {
        var stt = new MockSpeechToText();
        var composer = new ComposerStateController(speechToText: stt);
        composer.InsertText("draft");

        await Assert.That(composer.SpeechToText.IsAvailable).IsTrue();
        await Assert.That(await composer.ToggleDictationAsync(agentStreaming: false)).IsTrue();
        await Assert.That(composer.Dictation.Status).IsEqualTo(DictationStatus.Listening);
        await Assert.That(composer.Buffer.SnapshotText()).IsEqualTo("draft");

        stt.Partial("hello");
        await Assert.That(composer.Buffer.SnapshotText()).IsEqualTo("draft hello");
        await Assert.That(composer.State.Draft).IsEqualTo("draft hello");
        stt.Partial("hello world");
        await Assert.That(composer.Buffer.SnapshotText()).IsEqualTo("draft hello world");
        await Assert.That(composer.Dictation.Status).IsEqualTo(DictationStatus.Transcribing);

        stt.Final("hello world");
        stt.Final("ignored");
        await Assert.That(composer.Buffer.SnapshotText()).IsEqualTo("draft hello world");
        await Assert.That(composer.Dictation.CommitCount).IsEqualTo(1);
        await Assert.That(composer.Dictation.IsActive).IsFalse();
        await Assert.That(composer.Dictation.StatusLabel).IsEqualTo("");
    }

    [Test]
    public async Task Dictation_Controller_CancelRestoresBaseline_AndRefusalRecordsReason()
    {
        var stt = new MockSpeechToText(finalOnStop: "late final");
        var composer = new ComposerStateController(speechToText: stt);
        composer.InsertText("draft");
        _ = await composer.ToggleDictationAsync(agentStreaming: false);
        stt.Partial("half");
        await composer.CancelDictationAsync();

        await Assert.That(composer.Buffer.SnapshotText()).IsEqualTo("draft");
        await Assert.That(composer.Dictation.CommitCount).IsEqualTo(0);
        await Assert.That(composer.Dictation.IsActive).IsFalse();

        var refused = new ComposerStateController(speechToText: new MockSpeechToText());
        bool started = await refused.ToggleDictationAsync(agentStreaming: true);
        await Assert.That(started).IsFalse();
        await Assert.That(refused.DictationRejection).IsNotNull();
        await Assert.That(refused.Dictation.Status).IsEqualTo(DictationStatus.Idle);
    }

    [Test]
    public async Task PromptSubmitPolicy_ClassifiesAllRoutes()
    {
        await Assert.That(PromptSubmitPolicy.Classify("   ", false).Kind).IsEqualTo(PromptSubmitKind.Empty);
        await Assert.That(PromptSubmitPolicy.Classify("/help", false).Kind).IsEqualTo(PromptSubmitKind.SlashCommand);
        await Assert.That(PromptSubmitPolicy.Classify("/help", true).Kind).IsEqualTo(PromptSubmitKind.BusySlash);
        await Assert.That(PromptSubmitPolicy.Classify("hello", false).Kind).IsEqualTo(PromptSubmitKind.Prompt);
        await Assert.That(PromptSubmitPolicy.Classify("  hello  ", true).Kind).IsEqualTo(PromptSubmitKind.QueueWhileBusy);
        await Assert.That(PromptSubmitPolicy.Classify("  hello  ", true).Text).IsEqualTo("hello");

        PromptSubmitDecision shell = PromptSubmitPolicy.Classify("  !ls -la  ", false);
        await Assert.That(shell.Kind).IsEqualTo(PromptSubmitKind.LocalShell);
        await Assert.That(shell.Payload).IsEqualTo("ls -la");

        PromptSubmitDecision notShell = PromptSubmitPolicy.Classify("!= comparison", false);
        await Assert.That(notShell.Kind).IsEqualTo(PromptSubmitKind.Prompt);
        await Assert.That(notShell.Text).IsEqualTo("!= comparison");
    }

    [Test]
    public async Task SessionPromptHistoryController_IsolatesSessionsAndRefillsRail()
    {
        var composer = new ComposerStateController();
        var history = new SessionPromptHistoryController(composer, new FakePromptHistoryStore());

        history.Record("session-A", "  first prompt  ");
        history.Record("session-A", "second prompt");
        history.Record("session-A", "   ");
        history.Sync("session-A");

        await Assert.That(composer.History.Count).IsEqualTo(2);
        await Assert.That(composer.TryRecallPrevious(string.Empty, out var newest)).IsTrue();
        await Assert.That(newest).IsEqualTo("second prompt");

        history.Sync("session-B");
        await Assert.That(composer.History.Count).IsEqualTo(0);

        history.Sync("session-A");
        await Assert.That(composer.History.Count).IsEqualTo(2);
        await Assert.That(composer.TryRecallPrevious(string.Empty, out var again)).IsTrue();
        await Assert.That(again).IsEqualTo("second prompt");
    }

    [Test]
    public async Task ComposerState_SecretSentinel_NoRawKeyFieldsOrLeakInDefaultToString()
    {
        const string sentinel = "sk-COMPOSER-SENTINEL-DO-NOT-LEAK";
        string[] forbidden = ["ApiKey", "Secret", "Password", "Token"];
        foreach (string name in typeof(ComposerUiState).GetProperties().Select(p => p.Name))
        {
            await Assert.That(forbidden.Any(f => name.Contains(f, StringComparison.OrdinalIgnoreCase))).IsFalse()
                .Because($"ComposerUiState.{name} must not be a raw secret channel");
        }

        string state = new HarborUiState().ToString();
        await Assert.That(state.Contains(sentinel, StringComparison.Ordinal)).IsFalse();
        await Assert.That(new ComposerUiState().ToString().Contains(sentinel, StringComparison.Ordinal)).IsFalse();
    }

    [Test]
    [NotInParallel("alloc-tripwire")]
    public async Task SteadyState_BufferSync_AllocatesNothing()
    {
        if (!OperatingSystem.IsLinux())
        {
            Skip.Test("Tripwire is Linux-only: GC accounting varies across OS runtimes.");
            return;
        }

        var composer = new ComposerStateController();
        composer.InsertText(new string('x', 2000));
        composer.SyncBufferFromState();

        for (int i = 0; i < 256; i++)
        {
            composer.SyncBufferFromState();
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 2000; i++)
        {
            composer.SyncBufferFromState();
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        await Assert.That(allocated).IsLessThanOrEqualTo(0L)
            .Because($"unchanged SyncBufferFromState must not allocate per frame/key; measured {allocated} B");
    }
}
