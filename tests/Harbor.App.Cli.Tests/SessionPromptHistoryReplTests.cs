// SessionPromptHistoryReplTests.cs — issue #3111, atomic slice 7.
//
// SessionPromptHistory was a bounded, session-keyed store with zero callers in
// src/ or apps/. The REPL now records every submitted line against the active
// SessionId and refills the composer's readline rail from that store whenever
// the session changes. These tests drive the same SessionPromptHistory owner
// the input loop calls and read the composer buffer a terminal would paint,
// proving that Up/Down cannot surface a prompt from another session.

using Harbor.App.Cli.Repl;
using Harbor.Tui.CellForge.Host;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Ui.Framework.Rendering.Input;

namespace Harbor.App.Cli.Tests;

public class SessionPromptHistoryReplTests
{
    [Test]
    public async Task UpDownRecall_IsIsolatedPerSession()
    {
        const string sessionA = "session-A";
        const string sessionB = "session-B";
        var composer = new ComposerController();
        var history = new SessionPromptHistory(composer, new BuiltinStore());

        // Two submits in A, recorded and bound exactly as the input loop does.
        history.Record(sessionA, "  first prompt  ");
        history.Record(sessionA, "second prompt");
        history.Sync(sessionA);

        await Assert.That(composer.History.Count).IsEqualTo(2);

        // Newest first on the first Up, older on the next.
        composer.Buffer.Clear();
        composer.HandleKey(KeyEvent.Simple(KeyCode.Up));
        await Assert.That(composer.Buffer.SnapshotText()).IsEqualTo("second prompt");
        composer.HandleKey(KeyEvent.Simple(KeyCode.Up));
        await Assert.That(composer.Buffer.SnapshotText()).IsEqualTo("first prompt");

        // Switch to B: nothing was submitted there, so Up recalls nothing even
        // though A still holds two prompts in the backing store.
        history.Sync(sessionB);
        await Assert.That(composer.History.Count).IsEqualTo(0);
        composer.Buffer.Clear();
        composer.HandleKey(KeyEvent.Simple(KeyCode.Up));
        await Assert.That(composer.Buffer.SnapshotText()).IsEqualTo(string.Empty);

        // Return to A: the prompts are still there, newest first again.
        history.Sync(sessionA);
        await Assert.That(composer.History.Count).IsEqualTo(2);
        composer.Buffer.Clear();
        composer.HandleKey(KeyEvent.Simple(KeyCode.Up));
        await Assert.That(composer.Buffer.SnapshotText()).IsEqualTo("second prompt");
    }

    [Test]
    public async Task Sync_SameSession_KeepsRail_AndSwitchResetsIt()
    {
        const string sessionA = "session-A";
        const string sessionB = "session-B";
        var composer = new ComposerController();
        var history = new SessionPromptHistory(composer, new BuiltinStore());

        history.Record(sessionA, "alpha");
        history.Sync(sessionA);
        composer.PushSubmitted("rail-only");
        history.Sync(sessionA);
        await Assert.That(composer.History.Count).IsEqualTo(2)
            .Because("an unchanged session id does not repopulate or clear the rail");

        history.Sync(sessionB);
        await Assert.That(composer.History.Count).IsEqualTo(0)
            .Because("a session switch clears the previous conversation's raw rail");

        history.Sync(sessionA);
        await Assert.That(composer.History.Count).IsEqualTo(1)
            .Because("the backing store survives the switch and refills the rail");
        composer.Buffer.Clear();
        composer.HandleKey(KeyEvent.Simple(KeyCode.Up));
        await Assert.That(composer.Buffer.SnapshotText()).IsEqualTo("alpha");
    }

    [Test]
    public async Task Record_TrimsAndIgnoresBlankPrompts()
    {
        var composer = new ComposerController();
        var history = new SessionPromptHistory(composer, new BuiltinStore());

        history.Record("session-1", "  padded  ");
        history.Record("session-1", "   ");
        history.Record("session-1", null);
        history.Sync("session-1");

        await Assert.That(composer.History.Count).IsEqualTo(1);
        composer.Buffer.Clear();
        composer.HandleKey(KeyEvent.Simple(KeyCode.Up));
        await Assert.That(composer.Buffer.SnapshotText()).IsEqualTo("padded");
    }
}

internal sealed class BuiltinStore : Harbor.Ui.App.Composer.IPromptHistoryStore
{
    private readonly Harbor.Tools.Builtin.SessionPromptHistory _store = new();

    public void Record(string sessionId, string? text) =>
        _store.Record(Harbor.Abstractions.Models.Identifiers.SessionId.Create(sessionId), text);

    public int Count(string sessionId) =>
        _store.Count(Harbor.Abstractions.Models.Identifiers.SessionId.Create(sessionId));

    public string? At(string sessionId, int indexFromNewest) =>
        _store.At(Harbor.Abstractions.Models.Identifiers.SessionId.Create(sessionId), indexFromNewest);
}
