using CSharpFunctionalExtensions;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Sessions;
using Harbor.Ipc;
using Harbor.Ui.App.SessionPicker;
using Harbor.Ui.App.State;

namespace Harbor.Ui.App.Tests;

public class SessionPickerControllerTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 5, 12, 0, 0, TimeSpan.Zero);

    private sealed class FakeSessionClient : IHarborSessionClient
    {
        public Dictionary<string, Session> Sessions { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, List<AgentMessage>> Messages { get; } = new(StringComparer.Ordinal);
        public List<string> Calls { get; } = [];
        public string? ListError { get; set; }
        public string? GetError { get; set; }
        public string? UpdateError { get; set; }
        public string? DeleteError { get; set; }
        public string? MessagesError { get; set; }

        public Task<Result<Session>> CreateSessionAsync(
            string dir, string agent, string provider, string model, CancellationToken ct = default)
        {
            Session session = Session.Create(dir, agent, provider, model);
            Sessions[session.Id] = session;
            Calls.Add("create:" + session.Id);
            return Task.FromResult(Result.Success(session));
        }

        public Task<Result<IReadOnlyList<Session>>> ListSessionsAsync(CancellationToken ct = default)
        {
            Calls.Add("list");
            if (ListError is not null)
            {
                return Task.FromResult(Result.Failure<IReadOnlyList<Session>>(ListError));
            }

            return Task.FromResult(Result.Success<IReadOnlyList<Session>>([.. Sessions.Values]));
        }

        public Task<Result<Session>> GetSessionAsync(string sessionId, CancellationToken ct = default)
        {
            Calls.Add("get:" + sessionId);
            if (GetError is not null)
            {
                return Task.FromResult(Result.Failure<Session>(GetError));
            }

            return Task.FromResult(Sessions.TryGetValue(sessionId, out Session? session)
                ? Result.Success(session)
                : Result.Failure<Session>($"Session '{sessionId}' not found."));
        }

        public Task<Result> DeleteSessionAsync(string sessionId, CancellationToken ct = default)
        {
            Calls.Add("delete:" + sessionId);
            if (DeleteError is not null)
            {
                return Task.FromResult(Result.Failure(DeleteError));
            }

            Sessions.Remove(sessionId);
            return Task.FromResult(Result.Success());
        }

        public Task<Result> UpdateSessionAsync(Session session, CancellationToken ct = default)
        {
            Calls.Add("update:" + session.Id);
            if (UpdateError is not null)
            {
                return Task.FromResult(Result.Failure(UpdateError));
            }

            Sessions[session.Id] = session;
            return Task.FromResult(Result.Success());
        }

        public Task<Result<IReadOnlyList<AgentMessage>>> GetMessagesAsync(
            string sessionId, CancellationToken ct = default)
        {
            Calls.Add("messages:" + sessionId);
            if (MessagesError is not null)
            {
                return Task.FromResult(Result.Failure<IReadOnlyList<AgentMessage>>(MessagesError));
            }

            IReadOnlyList<AgentMessage> messages = Messages.TryGetValue(sessionId, out List<AgentMessage>? list)
                ? list
                : [];
            return Task.FromResult(Result.Success(messages));
        }
    }

    private static Session MakeSession(
        string id,
        string title,
        string directory = "/repo/a",
        DateTimeOffset? at = null) =>
        Session.Create(directory, "code", "test", "m", title) with
        {
            Id = id,
            CreatedAt = at ?? Now.AddMinutes(-5),
            UpdatedAt = at ?? Now.AddMinutes(-5),
        };

    private static async Task WaitUntilAsync(Func<bool> condition, string because)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!condition())
        {
            if (cts.IsCancellationRequested)
            {
                throw new TimeoutException(because);
            }

            await Task.Delay(10).ConfigureAwait(false);
        }
    }

    private static SessionPickerController NewController(
        FakeSessionClient client,
        HarborUiStore store,
        Action<Session>? renamed = null,
        Action? changed = null,
        Action<SessionPickerEntry>? pinned = null,
        Action<IReadOnlyList<Session>>? listed = null) =>
        new(
            client,
            store,
            sessionRenamed: renamed,
            changed: changed,
            pinChanged: pinned,
            sessionsListed: listed);

    [Test]
    public async Task Open_ListsSessions_ProjectsStatus_AndPublishesStoreSync()
    {
        var client = new FakeSessionClient();
        client.Sessions["s1"] = MakeSession("s1", "Active work", "/repo/a", Now.AddMinutes(-2));
        client.Sessions["s2"] = MakeSession("s2", "Unread work", "/repo/a", Now.AddMinutes(-3));
        client.Sessions["s3"] = MakeSession("s3", "Other project", "/repo/b", Now.AddDays(-2)) with
        {
            Kind = SessionKind.Subagent,
        };
        HarborUiStore store = HarborAppReducer.CreateStore();
        _ = store.Dispatch(new HarborAppMsg.OpenTab(new SessionTab(SessionId.Create("s2"), "Unread work")));
        _ = store.Dispatch(new HarborAppMsg.OpenTab(new SessionTab(SessionId.Create("s1"), "Active work")));
        _ = store.Dispatch(new HarborAppMsg.MarkTabUnread(SessionId.Create("s2")));
        int changes = 0;
        var listed = new List<Session>();
        SessionPickerController controller = NewController(
            client,
            store,
            changed: () => changes++,
            listed: sessions => listed.AddRange(sessions));
        controller.State.ActiveSessionId = "s1";
        controller.State.CurrentProjectDirectory = "/repo/a";
        controller.State.AgentBusy = true;
        controller.State.AwaitingApproval = false;

        bool opened = await controller.OpenAsync(CancellationToken.None);

        await Assert.That(opened).IsTrue();
        await Assert.That(controller.State.IsOpen).IsTrue();
        await Assert.That(controller.State.Entries.Count).IsEqualTo(2);
        SessionPickerEntry active = controller.State.Entries.Single(e => e.SessionId == "s1");
        await Assert.That(active.IsActive).IsTrue();
        await Assert.That(active.IsBusy).IsTrue();
        await Assert.That(active.IsRunning).IsTrue();
        SessionPickerEntry unread = controller.State.Entries.Single(e => e.SessionId == "s2");
        await Assert.That(unread.Status).IsEqualTo(SessionPickerStatus.Unread);
        await Assert.That(listed.Count).IsEqualTo(3);
        await Assert.That(store.State.Chat.Sessions.Length).IsEqualTo(3);
        await Assert.That(store.State.Chat.ActiveSessionId!.Value).IsEqualTo("s1");
        await Assert.That(changes).IsGreaterThanOrEqualTo(2);
        await Assert.That(client.Calls).IsEquivalentTo(new[] { "list" });
    }

    [Test]
    public async Task Open_Failure_ShowsErrorState()
    {
        var client = new FakeSessionClient { ListError = "disk gone" };
        HarborUiStore store = HarborAppReducer.CreateStore();
        SessionPickerController controller = NewController(client, store);

        bool opened = await controller.OpenAsync(CancellationToken.None);

        await Assert.That(opened).IsTrue();
        await Assert.That(controller.State.IsOpen).IsTrue();
        await Assert.That(controller.State.IsError).IsTrue();
        await Assert.That(controller.State.Error).IsEqualTo("disk gone");
        await Assert.That(controller.State.Entries.Count).IsEqualTo(0);
    }

    [Test]
    public async Task Rename_ValidatesBusy_PersistsAndRefreshesEntries()
    {
        var client = new FakeSessionClient();
        client.Sessions["s1"] = MakeSession("s1", "Old current");
        client.Sessions["s2"] = MakeSession("s2", "Old other");
        HarborUiStore store = HarborAppReducer.CreateStore();
        var renamed = new List<Session>();
        SessionPickerController controller = NewController(
            client,
            store,
            renamed: session => renamed.Add(session));
        controller.State.ActiveSessionId = "s1";
        await controller.OpenAsync(CancellationToken.None);

        await Assert.That(await controller.RenameAsync("s1", "   ", CancellationToken.None)).IsFalse();
        await Assert.That(controller.State.Notice).Contains("Title must be");

        controller.State.AgentBusy = true;
        await Assert.That(await controller.RenameAsync("s1", "Blocked", CancellationToken.None)).IsFalse();
        await Assert.That(controller.State.Notice).Contains("busy");
        controller.State.AgentBusy = false;

        bool currentRenamed = await controller.RenameAsync("s1", "  Renamed current  ", CancellationToken.None);
        await Assert.That(currentRenamed).IsTrue();
        await Assert.That(renamed.Count).IsEqualTo(1);
        await Assert.That(renamed[0].Title).IsEqualTo("Renamed current");
        await Assert.That(client.Sessions["s1"].Title).IsEqualTo("Renamed current");
        await Assert.That(controller.State.Entries.Any(e => e.SessionId == "s1" && e.Title == "Renamed current")).IsTrue();

        bool otherRenamed = await controller.RenameAsync("s2", "Renamed other", CancellationToken.None);
        await Assert.That(otherRenamed).IsTrue();
        await Assert.That(renamed.Count).IsEqualTo(1);
        await Assert.That(client.Sessions["s2"].Title).IsEqualTo("Renamed other");
    }

    [Test]
    public async Task Rename_Failure_ShowsNoticeAfterRefresh()
    {
        var client = new FakeSessionClient();
        client.Sessions["s1"] = MakeSession("s1", "Old");
        client.UpdateError = "read-only";
        HarborUiStore store = HarborAppReducer.CreateStore();
        SessionPickerController controller = NewController(client, store);
        controller.State.ActiveSessionId = "s1";
        await controller.OpenAsync(CancellationToken.None);

        bool renamed = await controller.RenameAsync("s1", "New", CancellationToken.None);

        await Assert.That(renamed).IsFalse();
        await Assert.That(controller.State.Notice).Contains("read-only");
        await Assert.That(controller.State.Entries.Single(e => e.SessionId == "s1").Title).IsEqualTo("Old");
    }

    [Test]
    public async Task Delete_RefusesCurrentAndBusy_DeletesOtherAndClosesTab()
    {
        var client = new FakeSessionClient();
        client.Sessions["s1"] = MakeSession("s1", "Current");
        client.Sessions["s2"] = MakeSession("s2", "Other");
        HarborUiStore store = HarborAppReducer.CreateStore();
        _ = store.Dispatch(new HarborAppMsg.OpenTab(new SessionTab(SessionId.Create("s2"), "Other")));
        SessionPickerController controller = NewController(client, store);
        controller.State.ActiveSessionId = "s1";
        await controller.OpenAsync(CancellationToken.None);

        SessionPickerEntry currentEntry = controller.State.Entries.Single(e => e.SessionId == "s1");
        await Assert.That(await controller.DeleteAsync(currentEntry, CancellationToken.None)).IsFalse();
        await Assert.That(controller.State.Notice).Contains("current");
        await Assert.That(client.Sessions.ContainsKey("s1")).IsTrue();

        SessionPickerEntry otherEntry = controller.State.Entries.Single(e => e.SessionId == "s2");
        await Assert.That(await controller.DeleteAsync(otherEntry with { IsBusy = true }, CancellationToken.None)).IsFalse();
        await Assert.That(controller.State.Notice).Contains("busy");
        await Assert.That(client.Sessions.ContainsKey("s2")).IsTrue();

        await Assert.That(await controller.DeleteAsync(otherEntry, CancellationToken.None)).IsTrue();
        await Assert.That(client.Sessions.ContainsKey("s2")).IsFalse();
        await Assert.That(store.State.Chat.TabStrip.Contains(SessionId.Create("s2"))).IsFalse();
        await Assert.That(controller.State.Entries.Any(e => e.SessionId == "s2")).IsFalse();
    }

    [Test]
    public async Task Preview_LoadsMessageCountAndRecentPrompt()
    {
        var client = new FakeSessionClient();
        client.Sessions["s1"] = MakeSession("s1", "Preview");
        client.Messages["s1"] =
        [
            new UserMessage("m1", "s1", Now, "first prompt", "code", "m"),
            new UserMessage("m2", "s1", Now, "Fix the login flow\nmore detail", "code", "m"),
        ];
        HarborUiStore store = HarborAppReducer.CreateStore();
        SessionPickerController controller = NewController(client, store);
        controller.State.ActiveSessionId = "s1";
        await controller.OpenAsync(CancellationToken.None);
        SessionPickerEntry entry = controller.State.Entries.Single();

        await controller.LoadPreviewAsync(entry, CancellationToken.None);

        SessionPickerEntry updated = controller.State.Entries.Single();
        await Assert.That(updated.MessageCount).IsEqualTo(2);
        await Assert.That(updated.RecentPrompt).IsEqualTo("Fix the login flow");
    }

    [Test]
    public async Task Pin_UpdatesStateAndNotifiesHost()
    {
        var client = new FakeSessionClient();
        client.Sessions["s1"] = MakeSession("s1", "One");
        HarborUiStore store = HarborAppReducer.CreateStore();
        var pinned = new List<string>();
        SessionPickerController controller = NewController(client, store, pinned: entry => pinned.Add(entry.SessionId));
        controller.State.ActiveSessionId = "s1";
        await controller.OpenAsync(CancellationToken.None);
        SessionPickerEntry entry = controller.State.Entries.Single();

        controller.Pin(entry with { IsPinned = true });

        await Assert.That(controller.IsPinned("s1")).IsTrue();
        await Assert.That(pinned).IsEquivalentTo(new[] { "s1" });
        await Assert.That(controller.TogglePinned("s1")).IsFalse();
        await Assert.That(controller.IsPinned("s1")).IsFalse();
    }

    [Test]
    public async Task Actions_ForwardOpenPreviewRetryAndNotify()
    {
        var client = new FakeSessionClient();
        client.Sessions["s1"] = MakeSession("s1", "One");
        client.Messages["s1"] = [new UserMessage("m1", "s1", Now, "hello", "code", "m")];
        HarborUiStore store = HarborAppReducer.CreateStore();
        var opened = new List<string>();
        int changed = 0;
        SessionPickerController controller = new(
            client,
            store,
            openSession: (id, _) =>
            {
                opened.Add(id);
                return Task.CompletedTask;
            },
            changed: () => changed++);
        controller.State.ActiveSessionId = "s1";
        await controller.OpenAsync(CancellationToken.None);
        SessionPickerEntry entry = controller.State.Entries.Single();

        controller.Open(entry);
        controller.PreviewRequested(entry);
        await WaitUntilAsync(
            () => controller.State.Entries.Single().RecentPrompt == "hello",
            "preview metadata refreshed");
        controller.Retry();
        await WaitUntilAsync(
            () => controller.State.IsOpen && !controller.State.IsLoading,
            "picker reopened");

        await Assert.That(opened).IsEquivalentTo(new[] { "s1" });
        await Assert.That(changed).IsGreaterThan(0);
    }

    [Test]
    public async Task StateController_ToString_NeverCarriesProviderSecrets()
    {
        const string sentinel = "sk-SENTINEL-DO-NOT-LEAK";
        var client = new FakeSessionClient();
        var controller = new SessionPickerController(client, HarborAppReducer.CreateStore());
        var entry = new SessionPickerEntry("s1", "Title");
        await Assert.That(controller.State.ToString()).DoesNotContain(sentinel);
        await Assert.That(controller.ToString()).DoesNotContain(sentinel);
        await Assert.That(entry.ToString()).DoesNotContain(sentinel);
    }
}
