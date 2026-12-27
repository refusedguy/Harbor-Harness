using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Git;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Providers;
using Harbor.Abstractions.Sessions;
using Harbor.Application.Configuration;
using Harbor.Ipc.Client;
using Harbor.Ipc.InProcess;
using Harbor.Ipc.Operations;
using Harbor.Ipc.Protocol;
using Harbor.Ipc.Server;
using Harbor.TestKit;
using Harbor.Ui.Framework.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TUnit.Core;

namespace Harbor.Ipc.Tests;

/// <summary>
///     Local/remote parity for the I2 daemon operations: both
///     <see cref="InProcessHarborClient" /> and <see cref="IpcHarborClient" />
///     drive the same shared <see cref="HarborDaemonOperations" /> and must
///     return equivalent results, DTOs and error strings.
/// </summary>
[NotInParallel("ipc")]
public class OperationsParityTests
{
    [Test]
    [Timeout(60_000)]
    public async Task SessionReadOperations_HaveParityAcrossInProcessAndIpc()
    {
        await using ClientPair pair = await ClientPair.StartAsync();
        ISessionStore store = pair.Sp.GetRequiredService<ISessionStore>();
        DateTimeOffset baseTime = new(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);

        var sessions = new List<Session>();
        for (int i = 0; i < 5; i++)
        {
            Result<Session> created = await store.CreateAsync(
                $"/tmp/ipc-parity-{i}", "code", "ollama", "test-model");
            Session updated = created.Value with
            {
                Title = $"Session {i}",
                CreatedAt = baseTime.AddMinutes(i),
                UpdatedAt = baseTime.AddMinutes(i),
            };
            await store.UpdateAsync(updated);
            sessions.Add(updated);
        }

        // Paging parity: same keyset order, cursors and page shape.
        Result<SessionPage> inProcessPage = await pair.InProcess.ListSessionsPageAsync(
            new SessionListQuery(Limit: 2));
        Result<SessionPage> ipcPage = await pair.Ipc.ListSessionsPageAsync(
            new SessionListQuery(Limit: 2));
        await Assert.That(inProcessPage.IsSuccess).IsTrue();
        await Assert.That(ipcPage.IsSuccess).IsTrue();
        await Assert.That(DescribePage(ipcPage.Value)).IsEqualTo(DescribePage(inProcessPage.Value));
        await Assert.That(inProcessPage.Value.HasMore).IsTrue();

        Result<SessionPage> inProcessSecond = await pair.InProcess.ListSessionsPageAsync(
            new SessionListQuery(Limit: 2, Cursor: inProcessPage.Value.NextCursor));
        Result<SessionPage> ipcSecond = await pair.Ipc.ListSessionsPageAsync(
            new SessionListQuery(Limit: 2, Cursor: ipcPage.Value.NextCursor));
        await Assert.That(DescribePage(ipcSecond.Value)).IsEqualTo(DescribePage(inProcessSecond.Value));
        await Assert.That(inProcessSecond.Value.Sessions.Count).IsEqualTo(2);

        Result<SessionPage> inProcessBadLimit = await pair.InProcess.ListSessionsPageAsync(new SessionListQuery(Limit: 0));
        Result<SessionPage> ipcBadLimit = await pair.Ipc.ListSessionsPageAsync(new SessionListQuery(Limit: 0));
        await Assert.That(ipcBadLimit.Error).IsEqualTo(inProcessBadLimit.Error);
        await Assert.That(ipcBadLimit.Error).Contains(HarborClientErrors.InvalidRequest);

        // Stats parity.
        Session statsTarget = sessions[4];
        var metadata = new SessionMetadata(
            1.25m, 10, 20, 3, 4, 5, 2, TimeSpan.FromSeconds(1), IsCostKnown: true);
        await store.UpdateStatsAsync(statsTarget.Id, metadata);
        Result<SessionStatsInfo> inProcessStats = await pair.InProcess.GetSessionStatsAsync(statsTarget.Id);
        Result<SessionStatsInfo> ipcStats = await pair.Ipc.GetSessionStatsAsync(statsTarget.Id);
        await Assert.That(ipcStats.IsSuccess).IsTrue();
        await Assert.That(ipcStats.Value).IsEqualTo(inProcessStats.Value);
        await Assert.That(ipcStats.Value.Metadata).IsEqualTo(metadata);

        // Tree parity (root + child + grandchild).
        Session root = sessions[0];
        Session child = sessions[1] with { ParentSessionId = root.Id, Title = "Child" };
        await store.UpdateAsync(child);
        sessions[1] = child;
        Session grandchild = sessions[2] with { ParentSessionId = child.Id, Title = "Grandchild" };
        await store.UpdateAsync(grandchild);
        sessions[2] = grandchild;
        Result<SessionTreeResult> inProcessTree = await pair.InProcess.GetSessionTreeAsync(root.Id);
        Result<SessionTreeResult> ipcTree = await pair.Ipc.GetSessionTreeAsync(root.Id);
        await Assert.That(ipcTree.IsSuccess).IsTrue();
        await Assert.That(DescribeTree(ipcTree.Value)).IsEqualTo(DescribeTree(inProcessTree.Value));
        await Assert.That(ipcTree.Value.Entries.Count).IsEqualTo(3);
        await Assert.That(ipcTree.Value.Entries[0].Depth).IsEqualTo(0);
        await Assert.That(ipcTree.Value.Entries[1].Depth).IsEqualTo(1);
        await Assert.That(ipcTree.Value.Entries[2].Depth).IsEqualTo(2);

        // Search parity over title and message text.
        Session searchable = sessions[4];
        await store.AppendMessageAsync(
            searchable.Id,
            TestMessages.User("needle-parity-message", id: "m-search", sessionId: searchable.Id));
        Result<IReadOnlyList<Session>> inProcessSearch = await pair.InProcess.SearchSessionsAsync("needle-parity", 10);
        Result<IReadOnlyList<Session>> ipcSearch = await pair.Ipc.SearchSessionsAsync("needle-parity", 10);
        await Assert.That(ipcSearch.IsSuccess).IsTrue();
        await Assert.That(ipcSearch.Value.Select(s => s.Id).OrderBy(id => id, StringComparer.Ordinal))
            .IsEquivalentTo(inProcessSearch.Value.Select(s => s.Id).OrderBy(id => id, StringComparer.Ordinal));
        await Assert.That(ipcSearch.Value.Any(s => s.Id == searchable.Id)).IsTrue();

        // Transcript parity (and integrity fields).
        Session transcriptTarget = sessions[4];
        await store.AppendMessageAsync(
            transcriptTarget.Id,
            TestMessages.Assistant("reply-parity", id: "m-reply", sessionId: transcriptTarget.Id));
        Result<SessionTranscriptResult> inProcessTranscript = await pair.InProcess.GetTranscriptAsync(transcriptTarget.Id);
        Result<SessionTranscriptResult> ipcTranscript = await pair.Ipc.GetTranscriptAsync(transcriptTarget.Id);
        await Assert.That(ipcTranscript.IsSuccess).IsTrue();
        await Assert.That(ipcTranscript.Value.Messages.Select(m => m.Id))
            .IsEquivalentTo(inProcessTranscript.Value.Messages.Select(m => m.Id));
        await Assert.That(ipcTranscript.Value.UnreadableRecordCount).IsEqualTo(0);
        await Assert.That(ipcTranscript.Value.IsTailTruncated).IsFalse();
        await Assert.That(ipcTranscript.Value.UnclosedToolCallIds).IsEmpty();
    }

    [Test]
    [Timeout(60_000)]
    public async Task SessionMutationOperations_HaveParityAcrossInProcessAndIpc()
    {
        await using ClientPair pair = await ClientPair.StartAsync();
        ISessionStore store = pair.Sp.GetRequiredService<ISessionStore>();
        StubAgent agent = (StubAgent)pair.Sp.GetRequiredService<IAgent>();

        Result<Session> created = await store.CreateAsync("/tmp/ipc-mutate", "code", "ollama", "test-model");
        Session session = created.Value with { Title = "Mutate me" };
        await store.UpdateAsync(session);

        // Bind parity.
        Result<SessionBinding> inProcessBind = await pair.InProcess.BindSessionAsync(session.Id);
        Result<SessionBinding> ipcBind = await pair.Ipc.BindSessionAsync(session.Id);
        await Assert.That(inProcessBind.IsSuccess).IsTrue();
        await Assert.That(ipcBind.IsSuccess).IsTrue();
        await Assert.That(ipcBind.Value).IsEqualTo(inProcessBind.Value);
        await Assert.That(ipcBind.Value.Model).IsEqualTo("test-model");
        await Assert.That(ipcBind.Value.ProviderId).IsEqualTo("ollama");

        // Steering parity while the bound agent is running.
        agent.SetRunning(true);
        Result inProcessSteer = await pair.InProcess.SteerAsync(session.Id, "steer-local");
        Result ipcSteer = await pair.Ipc.SteerAsync(session.Id, "steer-remote");
        await Assert.That(inProcessSteer.IsSuccess).IsTrue();
        await Assert.That(ipcSteer.IsSuccess).IsTrue();
        await Assert.That(agent.Steered.Count).IsEqualTo(2);
        await Assert.That(agent.Steered.Select(m => ((UserMessage)m).Content))
            .IsEquivalentTo(new[] { "steer-local", "steer-remote" });

        Result inProcessSteerIdle = await pair.InProcess.SteerAsync("missing-session", "steer");
        Result ipcSteerIdle = await pair.Ipc.SteerAsync("missing-session", "steer");
        await Assert.That(ipcSteerIdle.Error).IsEqualTo(inProcessSteerIdle.Error);
        await Assert.That(ipcSteerIdle.Error).Contains(HarborClientErrors.SessionNotActive);

        // In-process session-scoped abort is real; IPC has no session-scoped wire tag.
        Result inProcessAbort = await pair.InProcess.AbortAsync(session.Id);
        Result ipcAbort = await pair.Ipc.AbortAsync(session.Id);
        await Assert.That(inProcessAbort.IsSuccess).IsTrue();
        await Assert.That(ipcAbort.IsFailure).IsTrue();
        await Assert.That(ipcAbort.Error).Contains(HarborClientErrors.Unsupported);
        agent.SetRunning(false);
        Result inProcessAbortIdle = await pair.InProcess.AbortAsync(session.Id);
        await Assert.That(inProcessAbortIdle.IsFailure).IsTrue();
        await Assert.That(inProcessAbortIdle.Error).Contains(HarborClientErrors.SessionNotActive);

        // Fork parity at a message boundary.
        Result<Session> forkSource = await store.CreateAsync("/tmp/ipc-fork", "code", "ollama", "test-model");
        Session forkParent = forkSource.Value with { Title = "Fork parent" };
        await store.UpdateAsync(forkParent);
        await store.AppendMessageAsync(forkParent.Id, TestMessages.User("one", id: "f-m1", sessionId: forkParent.Id));
        await store.AppendMessageAsync(forkParent.Id, TestMessages.User("two", id: "f-m2", sessionId: forkParent.Id));
        await store.AppendMessageAsync(forkParent.Id, TestMessages.User("three", id: "f-m3", sessionId: forkParent.Id));

        Result<Session> inProcessFork = await pair.InProcess.ForkSessionAsync(forkParent.Id, "f-m2");
        Result<Session> ipcFork = await pair.Ipc.ForkSessionAsync(forkParent.Id, "f-m2");
        await Assert.That(inProcessFork.IsSuccess).IsTrue();
        await Assert.That(ipcFork.IsSuccess).IsTrue();
        await Assert.That(ipcFork.Value.ParentSessionId).IsEqualTo(forkParent.Id);
        await Assert.That(ipcFork.Value.Title).IsEqualTo(inProcessFork.Value.Title);
        await Assert.That(ipcFork.Value.Agent).IsEqualTo(forkParent.Agent);
        await Assert.That(ipcFork.Value.Model).IsEqualTo(forkParent.Model);
        Result<IReadOnlyList<AgentMessage>> forkMessages = await store.GetMessagesAsync(ipcFork.Value.Id);
        await Assert.That(forkMessages.Value.Select(m => m.Id)).IsEquivalentTo(new[] { "f-m1", "f-m2" });

        // Rewind parity on two identical sessions.
        Result<Session> rewindOne = await store.CreateAsync("/tmp/ipc-rewind", "code", "ollama", "test-model");
        Result<Session> rewindTwo = await store.CreateAsync("/tmp/ipc-rewind", "code", "ollama", "test-model");
        foreach (Session target in new[] { rewindOne.Value, rewindTwo.Value })
        {
            await store.AppendMessageAsync(target.Id, TestMessages.User("r1", id: "r-m1", sessionId: target.Id));
            await store.AppendMessageAsync(target.Id, TestMessages.User("r2", id: "r-m2", sessionId: target.Id));
            await store.AppendMessageAsync(target.Id, TestMessages.User("r3", id: "r-m3", sessionId: target.Id));
        }

        Result<int> inProcessRewind = await pair.InProcess.RewindSessionAsync(rewindOne.Value.Id, "r-m2");
        Result<int> ipcRewind = await pair.Ipc.RewindSessionAsync(rewindTwo.Value.Id, "r-m2");
        await Assert.That(inProcessRewind.IsSuccess).IsTrue();
        await Assert.That(ipcRewind.IsSuccess).IsTrue();
        await Assert.That(ipcRewind.Value).IsEqualTo(inProcessRewind.Value);
        await Assert.That(ipcRewind.Value).IsEqualTo(1);
        Result<IReadOnlyList<AgentMessage>> rewoundMessages = await store.GetMessagesAsync(rewindTwo.Value.Id);
        await Assert.That(rewoundMessages.Value.Select(m => m.Id)).IsEquivalentTo(new[] { "r-m1", "r-m2" });

        // Retitle parity (explicit title, then missing-session error).
        Result<Session> inProcessRetitle = await pair.InProcess.RetitleSessionAsync(rewindOne.Value.Id, "Local title");
        Result<Session> ipcRetitle = await pair.Ipc.RetitleSessionAsync(rewindTwo.Value.Id, "Remote title");
        await Assert.That(inProcessRetitle.IsSuccess).IsTrue();
        await Assert.That(ipcRetitle.IsSuccess).IsTrue();
        await Assert.That(ipcRetitle.Value.Title).IsEqualTo("Remote title");
        await Assert.That(inProcessRetitle.Value.Title).IsEqualTo("Local title");

        Result<Session> inProcessMissing = await pair.InProcess.RetitleSessionAsync("missing", "Title");
        Result<Session> ipcMissing = await pair.Ipc.RetitleSessionAsync("missing", "Title");
        await Assert.That(ipcMissing.Error).IsEqualTo(inProcessMissing.Error);
    }

    [Test]
    [Timeout(60_000)]
    public async Task SettingsAndAuth_HaveParity_AndNeverLeakSecrets()
    {
        await using ClientPair pair = await ClientPair.StartAsync();
        TestConfigStore configStore = (TestConfigStore)pair.Sp.GetRequiredService<IConfigStore>();

        Result<HarborSettings> inProcessSettings = await pair.InProcess.GetSettingsAsync();
        Result<HarborSettings> ipcSettings = await pair.Ipc.GetSettingsAsync();
        await Assert.That(inProcessSettings.IsSuccess).IsTrue();
        await Assert.That(ipcSettings.IsSuccess).IsTrue();
        await Assert.That(ipcSettings.Value.DefaultProvider).IsEqualTo(inProcessSettings.Value.DefaultProvider);
        await Assert.That(ipcSettings.Value.DefaultModel).IsEqualTo(inProcessSettings.Value.DefaultModel);
        await Assert.That(ipcSettings.Value.DefaultAgent).IsEqualTo(inProcessSettings.Value.DefaultAgent);
        await Assert.That(ipcSettings.Value.EnabledSkills).IsNull();

        const string permissionsJson = "{\"code\":[{\"Permission\":\"bash\",\"Pattern\":\"*\",\"Action\":0}]}";
        Result<HarborSettings> updated = await pair.Ipc.UpdateSettingsAsync(new HarborSettingsPatch(
            DefaultProvider: "openrouter",
            DefaultModel: "openrouter/test-model",
            DefaultAgent: "plan",
            OnboardingCompleted: true,
            StorageBackend: "memory",
            EnabledPlugins: ["p1", "p2"],
            PermissionsJson: permissionsJson));
        await Assert.That(updated.IsSuccess).IsTrue();
        await Assert.That(updated.Value.DefaultProvider).IsEqualTo("openrouter");
        await Assert.That(updated.Value.DefaultModel).IsEqualTo("openrouter/test-model");
        await Assert.That(updated.Value.DefaultAgent).IsEqualTo("plan");
        await Assert.That(updated.Value.OnboardingCompleted).IsTrue();
        await Assert.That(updated.Value.StorageBackend).IsEqualTo("memory");
        await Assert.That(updated.Value.EnabledPlugins).IsEquivalentTo(new[] { "p1", "p2" });
        await Assert.That(updated.Value.PermissionsJson).IsEqualTo(permissionsJson);

        Result<HarborSettings> localRead = await pair.InProcess.GetSettingsAsync();
        await Assert.That(localRead.Value.DefaultProvider).IsEqualTo("openrouter");
        await Assert.That(localRead.Value.PermissionsJson).IsEqualTo(permissionsJson);
        await Assert.That(configStore.Snapshot.Permissions["code"].Count).IsEqualTo(1);

        Result<HarborSettings> localUpdate = await pair.InProcess.UpdateSettingsAsync(
            new HarborSettingsPatch(DefaultAgent: "code", EnabledPlugins: ["p3"]));
        await Assert.That(localUpdate.IsSuccess).IsTrue();
        Result<HarborSettings> remoteRead = await pair.Ipc.GetSettingsAsync();
        await Assert.That(remoteRead.Value.DefaultAgent).IsEqualTo("code");
        await Assert.That(remoteRead.Value.DefaultProvider).IsEqualTo("openrouter");
        await Assert.That(remoteRead.Value.EnabledPlugins).IsEquivalentTo(new[] { "p3" });

        Result<HarborSettings> localUnsupported = await pair.InProcess.UpdateSettingsAsync(
            new HarborSettingsPatch(EnabledSkills: ["s1"]));
        Result<HarborSettings> ipcUnsupported = await pair.Ipc.UpdateSettingsAsync(
            new HarborSettingsPatch(EnabledSkills: ["s1"]));
        await Assert.That(localUnsupported.IsFailure).IsTrue();
        await Assert.That(ipcUnsupported.IsFailure).IsTrue();
        await Assert.That(ipcUnsupported.Error).IsEqualTo(localUnsupported.Error);
        await Assert.That(ipcUnsupported.Error).Contains(HarborClientErrors.Unsupported);

        const string providerId = "test-provider-xyz";
        const string secret = "sk-parity-secret-sentinel-987654321";
        Result<ProviderAuthStatusInfo> setRemote = await pair.Ipc.SetProviderApiKeyAsync(providerId, secret);
        await Assert.That(setRemote.IsSuccess).IsTrue();
        await Assert.That(setRemote.Value.Configured).IsTrue();
        await Assert.That(setRemote.Value.KeyLength).IsEqualTo(secret.Length);
        await Assert.That(setRemote.Value.Source).IsEqualTo("config");
        await Assert.That(setRemote.Value.MaskedKey).IsNotNull();
        await Assert.That(setRemote.Value.MaskedKey!).DoesNotContain(secret);
        await Assert.That(setRemote.Value.ToString()).DoesNotContain(secret);

        Result<AuthStatusSnapshot> localStatus = await pair.InProcess.GetAuthStatusAsync();
        Result<AuthStatusSnapshot> remoteStatus = await pair.Ipc.GetAuthStatusAsync();
        await Assert.That(localStatus.IsSuccess).IsTrue();
        await Assert.That(remoteStatus.IsSuccess).IsTrue();
        ProviderAuthStatusInfo remoteProvider = remoteStatus.Value.Providers.Single(p => p.ProviderId == providerId);
        ProviderAuthStatusInfo localProvider = localStatus.Value.Providers.Single(p => p.ProviderId == providerId);
        await Assert.That(remoteProvider).IsEqualTo(localProvider);
        await Assert.That(remoteProvider.Configured).IsTrue();
        await Assert.That(remoteProvider.ToString()).DoesNotContain(secret);
        await Assert.That(localStatus.Value.ToString()).DoesNotContain(secret);

        StubProviderHealthCheck healthCheck = (StubProviderHealthCheck)pair.Sp.GetRequiredService<IProviderHealthCheck>();
        healthCheck.Health = Result.Failure<ProviderHealth>($"provider rejected key {secret}");
        Result<ProviderTestResult> localTest = await pair.InProcess.TestProviderAsync(providerId);
        Result<ProviderTestResult> remoteTest = await pair.Ipc.TestProviderAsync(providerId);
        await Assert.That(localTest.IsSuccess).IsTrue();
        await Assert.That(remoteTest.IsSuccess).IsTrue();
        await Assert.That(remoteTest.Value.Ok).IsFalse();
        await Assert.That(remoteTest.Value.Error).DoesNotContain(secret);
        await Assert.That(remoteTest.Value.Error).Contains("[redacted]");
        await Assert.That(remoteTest.Value).IsEqualTo(localTest.Value);

        Result<ProviderAuthStatusInfo> cleared = await pair.InProcess.ClearProviderApiKeyAsync(providerId);
        await Assert.That(cleared.IsSuccess).IsTrue();
        await Assert.That(cleared.Value.Configured).IsFalse();
        await Assert.That(cleared.Value.MaskedKey).IsNull();
        await Assert.That(cleared.Value.KeyLength).IsEqualTo(0);
        Result<AuthStatusSnapshot> afterClear = await pair.Ipc.GetAuthStatusAsync();
        await Assert.That(afterClear.IsSuccess).IsTrue();
        await Assert.That(afterClear.Value.Providers.Any(p => p.ProviderId == providerId && p.Configured))
            .IsFalse();

        Result<ProviderAuthStatusInfo> badKey = await pair.Ipc.SetProviderApiKeyAsync(providerId, "   ");
        await Assert.That(badKey.IsFailure).IsTrue();
        await Assert.That(badKey.Error).Contains(HarborClientErrors.InvalidRequest);
    }

    [Test]
    [Timeout(60_000)]
    public async Task PanelData_HasParity_AndUnsupportedKindsFailClosed()
    {
        string tempRoot = Path.Combine(
            Path.GetTempPath(), $"harbor-ipc-panel-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(Path.Combine(tempRoot, "src"));
            Directory.CreateDirectory(Path.Combine(tempRoot, "bin"));
            Directory.CreateDirectory(Path.Combine(tempRoot, "src", "nested"));
            await File.WriteAllTextAsync(Path.Combine(tempRoot, "README.md"), "hello");
            await File.WriteAllTextAsync(Path.Combine(tempRoot, "src", "a.cs"), "class A {}");
            await File.WriteAllTextAsync(Path.Combine(tempRoot, "src", "nested", "b.cs"), "class B {}");
            await File.WriteAllTextAsync(Path.Combine(tempRoot, "bin", "ignored.cs"), "class Ignored {}");
            string skillDir = Path.Combine(tempRoot, ".harbor", "skills", "alpha");
            Directory.CreateDirectory(skillDir);
            await File.WriteAllTextAsync(Path.Combine(skillDir, "SKILL.md"), "---\nname: alpha\n---\nbody");

            await using ClientPair pair = await ClientPair.StartAsync();
            ISessionStore store = pair.Sp.GetRequiredService<ISessionStore>();
            StubGitQuery git = (StubGitQuery)pair.Sp.GetRequiredService<IGitQuery>();
            git.Status = new GitWorkspaceStatus("feature/ipc", true, 3, "5 minutes ago");
            git.Worktrees =
            [
                new GitWorktreeInfo(tempRoot, "feature/ipc", false),
                new GitWorktreeInfo(Path.Combine(tempRoot, "wt"), null, true),
            ];

            ((InMemoryDiagnosticsPanel)pair.Sp.GetRequiredService<IDiagnosticsPanel>())
                .Log(LogLevel.Warning, "Harbor.Test", "panel-data-log-row");

            Result<Session> parent = await store.CreateAsync(tempRoot, "code", "ollama", "test-model");
            Session parentSession = parent.Value with { Title = "Parent" };
            await store.UpdateAsync(parentSession);
            Result<Session> child = await store.CreateAsync(tempRoot, "code", "ollama", "test-model");
            Session childSession = child.Value with
            {
                Title = "task(worker): child",
                ParentSessionId = parentSession.Id,
                Kind = SessionKind.Subagent,
            };
            await store.UpdateAsync(childSession);
            await store.UpdateStatsAsync(
                parentSession.Id,
                new SessionMetadata(0.5m, 100, 50, 0, 0, 0, 4, null, IsCostKnown: true));

            var queries = new List<PanelDataQuery>
            {
                new(PanelDataKind.Diagnostics, Limit: 10),
                new(PanelDataKind.SessionUsage, SessionId: parentSession.Id),
                new(PanelDataKind.Subagents, SessionId: parentSession.Id),
                new(PanelDataKind.LogsTail, Limit: 10),
                new(PanelDataKind.FileTree, Path: tempRoot, Limit: 50),
                new(PanelDataKind.DirectoryListing, Path: Path.Combine(tempRoot, "src"), Limit: 10),
                new(PanelDataKind.GitStatus, Path: tempRoot),
                new(PanelDataKind.WorktreeList, Path: tempRoot, Limit: 10),
                new(PanelDataKind.TurnChanges, SessionId: parentSession.Id, Limit: 10),
                new(PanelDataKind.SkillFreshnessReport, Path: tempRoot, Limit: 10),
            };

            var results = new Dictionary<PanelDataKind, string>();
            foreach (PanelDataQuery query in queries)
            {
                Result<PanelDataResult> local = await pair.InProcess.QueryPanelDataAsync(query);
                Result<PanelDataResult> remote = await pair.Ipc.QueryPanelDataAsync(query);
                await Assert.That(local.IsSuccess).IsTrue()
                    .Because($"{query.Kind} local: {(local.IsSuccess ? "ok" : local.Error)}");
                await Assert.That(remote.IsSuccess).IsTrue()
                    .Because($"{query.Kind} remote: {(remote.IsSuccess ? "ok" : remote.Error)}");
                await Assert.That(remote.Value.Kind).IsEqualTo(query.Kind);
                await Assert.That(remote.Value.DataJson).IsEqualTo(local.Value.DataJson)
                    .Because($"{query.Kind} JSON must be identical locally and remotely");
                await Assert.That(remote.Value.Cursor).IsEqualTo(local.Value.Cursor);
                await Assert.That(remote.Value.Truncated).IsEqualTo(local.Value.Truncated);
                results[query.Kind] = remote.Value.DataJson;
            }

            await Assert.That(results[PanelDataKind.LogsTail]).Contains("panel-data-log-row");
            await Assert.That(results[PanelDataKind.Diagnostics]).Contains("\"count\":0");
            await Assert.That(results[PanelDataKind.SessionUsage]).Contains(parentSession.Id);
            await Assert.That(results[PanelDataKind.Subagents]).Contains(childSession.Id);
            await Assert.That(results[PanelDataKind.FileTree]).Contains("a.cs");
            await Assert.That(results[PanelDataKind.FileTree]).Contains("nested");
            await Assert.That(results[PanelDataKind.FileTree]).DoesNotContain("ignored.cs");
            await Assert.That(results[PanelDataKind.DirectoryListing]).Contains("a.cs");
            await Assert.That(results[PanelDataKind.GitStatus]).Contains("feature/ipc");
            await Assert.That(results[PanelDataKind.WorktreeList]).Contains("feature/ipc");
            await Assert.That(results[PanelDataKind.SkillFreshnessReport]).Contains("alpha");
            await Assert.That(results[PanelDataKind.SkillFreshnessReport]).Contains("untracked");

            Result<PanelDataResult> unknownLocal = await pair.InProcess.QueryPanelDataAsync(
                new PanelDataQuery((PanelDataKind)999));
            Result<PanelDataResult> unknownRemote = await pair.Ipc.QueryPanelDataAsync(
                new PanelDataQuery((PanelDataKind)999));
            await Assert.That(unknownLocal.IsFailure).IsTrue();
            await Assert.That(unknownRemote.IsFailure).IsTrue();
            await Assert.That(unknownRemote.Error).IsEqualTo(unknownLocal.Error);
            await Assert.That(unknownRemote.Error).Contains(HarborClientErrors.Unsupported);

            Result<PanelDataResult> badLimitLocal = await pair.InProcess.QueryPanelDataAsync(
                new PanelDataQuery(PanelDataKind.Diagnostics, Limit: 0));
            Result<PanelDataResult> badLimitRemote = await pair.Ipc.QueryPanelDataAsync(
                new PanelDataQuery(PanelDataKind.Diagnostics, Limit: 0));
            await Assert.That(badLimitLocal.IsFailure).IsTrue();
            await Assert.That(badLimitRemote.IsFailure).IsTrue();
            await Assert.That(badLimitRemote.Error).IsEqualTo(badLimitLocal.Error);
            await Assert.That(badLimitRemote.Error).Contains(HarborClientErrors.InvalidRequest);

            // Absent optional service: diagnostics/logs report UNSUPPORTED, never fake success.
            var minimalOps = new HarborDaemonOperations(
                pair.Sp.GetRequiredService<IAgent>(),
                pair.Sp.GetRequiredService<IAgentRegistry>(),
                store,
                pair.Sp.GetRequiredService<IProviderRegistry>());
            Result<PanelDataResult> noDiagnostics = await minimalOps.QueryPanelDataAsync(
                new PanelDataQuery(PanelDataKind.Diagnostics));
            Result<PanelDataResult> noLogs = await minimalOps.QueryPanelDataAsync(
                new PanelDataQuery(PanelDataKind.LogsTail));
            await Assert.That(noDiagnostics.IsFailure).IsTrue();
            await Assert.That(noDiagnostics.Error).Contains(HarborClientErrors.Unsupported);
            await Assert.That(noLogs.IsFailure).IsTrue();
            await Assert.That(noLogs.Error).Contains(HarborClientErrors.Unsupported);
        }
        finally
        {
            try
            {
                Directory.Delete(tempRoot, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private static string DescribePage(SessionPage page) =>
        $"{page.HasMore}|{page.NextCursor}|{string.Join(',', page.Sessions.Select(s => s.Id))}";

    private static string DescribeTree(SessionTreeResult tree) =>
        $"{tree.RootSessionId}|{string.Join(',', tree.Entries.Select(e => $"{e.SessionId}:{e.ParentSessionId}:{e.Depth}:{e.Title}"))}";

    private sealed class ClientPair : IAsyncDisposable
    {
        private ClientPair(
            IServiceProvider sp,
            HarborIpcServer server,
            InProcessHarborClient inProcess,
            IpcHarborClient ipc)
        {
            Sp = sp;
            Server = server;
            InProcess = inProcess;
            Ipc = ipc;
        }

        public IServiceProvider Sp { get; }

        public HarborIpcServer Server { get; }

        public InProcessHarborClient InProcess { get; }

        public IpcHarborClient Ipc { get; }

        public static async Task<ClientPair> StartAsync()
        {
            IServiceProvider sp = TestHost.Build();
            sp.GetRequiredService<IAgentRegistry>().Register(
                AgentDefinition.CodeDefault("test-model", "ollama"));
            string pipe = TestHost.UniquePipeName("harbor-ipc-ops");
            var server = new HarborIpcServer(sp, pipe, sp.GetService<ILoggerFactory>());
            await server.StartAsync();
            var inProcess = new InProcessHarborClient(
                sp.GetRequiredService<IAgent>(),
                sp.GetRequiredService<IAgentRegistry>(),
                sp.GetRequiredService<ISessionStore>(),
                sp.GetRequiredService<IProviderRegistry>(),
                sp.GetRequiredService<Harbor.Abstractions.Tools.IToolRegistry>(),
                sp.GetRequiredService<IEventBus>(),
                sp.GetRequiredService<ILogger<InProcessHarborClient>>(),
                operations: TestHost.Operations(sp),
                broker: sp.GetService<InteractionBroker>());
            var ipc = new IpcHarborClient(
                pipe, sp.GetRequiredService<ILoggerFactory>().CreateLogger<IpcHarborClient>());
            await ipc.ConnectAsync();
            return new ClientPair(sp, server, inProcess, ipc);
        }

        public async ValueTask DisposeAsync()
        {
            await InProcess.DisposeAsync();
            await Ipc.DisposeAsync();
            await Server.DisposeAsync();
        }
    }
}
