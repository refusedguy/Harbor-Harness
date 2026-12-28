using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.App.Cli.Repl;
using Harbor.Tui.CellForge.Host;
using Harbor.Tui.CellForge.Host.Commands;
using Harbor.Storage.Memory;
using Harbor.TestKit;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.Commands;
using TUnit.Assertions;

using Harbor.Ui.App.State;
namespace Harbor.App.Cli.Tests;

/// <summary>
///     Fresh-session, /clear and last-tab-close behavior: an empty session
///     keeps the Welcome stage up until the first prompt while earlier
///     sessions stay persisted and switchable.
/// </summary>
public class WelcomeSessionTests
{
    [Test]
    public async Task NewSession_ClearsTimelineAndShowsWelcome_WithToastConfirmation()
    {
        var store = new MemorySessionStore();
        Session createdOld = (await store.CreateAsync("/tmp", "code", "test", "test-model")).Value;
        _ = await store.AppendMessageAsync(
            createdOld.Id, TestMessages.User("OLD-WELCOME-MARKER", sessionId: createdOld.Id));

        using var rig = ReplTestRig.Create(sessionStore: store, session: createdOld);
        rig.Bridge.AppendSystemLine("old transcript line");
        _ = rig.Runner._replStore.Dispatch(new HarborAppMsg.OpenTab(
            new SessionTab(SessionId.Create(createdOld.Id), "Old")));

        await new NewSessionCommand().ExecuteAsync(
            new TuiCommandContext(rig.Runner, "new"), CancellationToken.None);

        string newId = rig.Runner.SessionModel.Id;
        await Assert.That(newId).IsNotEqualTo(createdOld.Id);
        await Assert.That(rig.Runner._timeline.Count).IsEqualTo(0);
        await Assert.That(rig.Runner._replStore.State.Chat.Lines.Length).IsEqualTo(0);
        await Assert.That(rig.Screen.Timeline.Welcome.Enabled).IsTrue();
        await Assert.That(rig.Screen.Toasts.Count).IsGreaterThan(0);

        await RenderAsync(rig);

        await Assert.That(rig.Screen.Shell.Mode).IsEqualTo(ChatScreenMode.Welcome);
        await Assert.That(rig.Screen.Timeline.Stage.Visible).IsTrue();
        await Assert.That(rig.Runner._replStore.State.Chat.TabStrip.ActiveTabId!.Value).IsEqualTo(newId);
    }

    [Test]
    public async Task ClearCommand_IsCatalogued_AndReturnsToWelcomeWhileKeepingOldSessionSwitchable()
    {
        await Assert.That(SlashCommandCatalog.Find("/clear")!.Name).IsEqualTo("clear");
        var catalog = ReplCommandCatalog.CreateDefault();
        await Assert.That(catalog.TryResolve("clear", out var clear)).IsTrue();
        await Assert.That(clear!.Id).IsEqualTo("clear");

        var store = new MemorySessionStore();
        Session createdOld = (await store.CreateAsync("/tmp", "code", "test", "test-model")).Value;
        Session old = createdOld with { Title = "Old chat" };
        _ = await store.UpdateAsync(old);
        _ = await store.AppendMessageAsync(
            old.Id, TestMessages.User("OLD-CLEAR-MARKER", sessionId: old.Id));

        using var rig = ReplTestRig.Create(sessionStore: store, session: old);
        _ = rig.Runner._replStore.Dispatch(new HarborAppMsg.OpenTab(
            new SessionTab(SessionId.Create(old.Id), old.Title)));

        await clear.ExecuteAsync(new TuiCommandContext(rig.Runner, "clear"), CancellationToken.None);

        string newId = rig.Runner.SessionModel.Id;
        await Assert.That(newId).IsNotEqualTo(old.Id);
        await Assert.That(rig.Runner._timeline.Count).IsEqualTo(0);
        await Assert.That(rig.Runner._replStore.State.Chat.Lines.Length).IsEqualTo(0);
        await Assert.That(rig.Screen.Timeline.Welcome.Enabled).IsTrue();

        await RenderAsync(rig);
        await Assert.That(rig.Screen.Shell.Mode).IsEqualTo(ChatScreenMode.Welcome);

        var oldMessages = await store.GetMessagesAsync(old.Id);
        await Assert.That(oldMessages.IsSuccess).IsTrue();
        await Assert.That(oldMessages.Value.Count).IsEqualTo(1);

        await rig.Runner.Sessions.SwitchToSessionAsync(old.Id, CancellationToken.None);
        await Assert.That(rig.Runner.SessionModel.Id).IsEqualTo(old.Id);
        await Assert.That(rig.Runner._replStore.State.Chat.Lines.Any(
            l => l.Text.Contains("OLD-CLEAR-MARKER", StringComparison.Ordinal))).IsTrue();
    }

    private static async Task RenderAsync(ReplTestRig rig)
    {
        var renderer = new ReplFrameRenderer(rig.Runner);
        await renderer.RenderFrameAsync(CancellationToken.None);
    }
}
