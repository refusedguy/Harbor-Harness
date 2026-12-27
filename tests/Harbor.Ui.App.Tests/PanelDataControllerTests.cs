using CSharpFunctionalExtensions;
using Harbor.Ipc;
using Harbor.Ui.App.Client;
using Harbor.Ui.App.Panels;
using Harbor.Ui.App.State;
using Harbor.Ui.Framework.State;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;

namespace Harbor.Ui.App.Tests;

/// <summary>
///     ADR-088 S13: the panel-data client path. Every builtin panel query goes
///     through <see cref="IHarborPanelDataClient" /> / <see cref="IPanelDataGateway" />;
///     results decode into typed documents and fail closed on malformed data.
/// </summary>
public sealed class PanelDataControllerTests
{
    private const string DiagnosticsJson =
        "{\"count\":1,\"issues\":[{\"source\":\"language_server\",\"severity\":\"error\",\"producer\":\"csharp\",\"filePath\":\"src/a.cs\",\"line\":3,\"message\":\"CS0001\"}]}";

    private const string FileTreeJson =
        "{\"root\":\"/repo\",\"truncated\":false,\"entries\":[{\"name\":\"src\",\"path\":\"/repo/src\",\"type\":\"directory\",\"icon\":\"folder\",\"children\":[{\"name\":\"a.cs\",\"path\":\"/repo/src/a.cs\",\"type\":\"file\",\"icon\":\"code\"}]},{\"name\":\".gitignore\",\"path\":\"/repo/.gitignore\",\"type\":\"file\",\"icon\":\"file\"}]}";

    private const string WorktreeJson =
        "{\"worktrees\":[{\"path\":\"/wts/one\",\"branch\":\"main\",\"isBare\":false},{\"path\":\"/wts/bare.git\",\"branch\":null,\"isBare\":true}]}";

    private const string SkillJson =
        "{\"directory\":\"/repo\",\"entries\":[{\"name\":\"review\",\"installedHash\":\"aa\",\"lockedHash\":\"bb\",\"status\":\"changed\"}]}";

    private sealed class ScriptedPanelDataClient : IHarborPanelDataClient
    {
        private readonly Func<PanelDataQuery, Result<PanelDataResult>> _handler;

        public ScriptedPanelDataClient(Func<PanelDataQuery, Result<PanelDataResult>> handler) =>
            _handler = handler;

        public List<PanelDataQuery> Queries { get; } = [];

        public Task<Result<PanelDataResult>> QueryPanelDataAsync(
            PanelDataQuery query,
            CancellationToken ct = default)
        {
            Queries.Add(query);
            return Task.FromResult(_handler(query));
        }
    }

    private sealed class RecordingFallback : IFileTreeLoader
    {
        public List<(string PanelId, string Directory)> Requests { get; } = [];

        public void Request(string panelId, string directory, HarborUiStore? store) =>
            Requests.Add((panelId, directory));

        public void CancelPanelLoad(string panelId)
        {
        }
    }

    [Test]
    public async Task TypedQueries_ForwardQueryShape_AndDecodeDocuments()
    {
        var client = new ScriptedPanelDataClient(query => Result.Success(new PanelDataResult(
            (int)query.Kind,
            query.Kind switch
            {
                PanelDataKind.Diagnostics => DiagnosticsJson,
                PanelDataKind.FileTree => FileTreeJson,
                PanelDataKind.WorktreeList => WorktreeJson,
                PanelDataKind.SkillFreshnessReport => SkillJson,
                _ => "{}",
            })));
        using var controller = new PanelDataController(client);

        Result<DiagnosticsPanelDocument> diagnostics = await controller.GetDiagnosticsAsync(5);
        Result<FileTreeDocument> tree = await controller.GetFileTreeAsync("/repo", 10);
        Result<WorktreeListDocument> worktrees = await controller.GetWorktreeListAsync("/repo");
        Result<SkillFreshnessDocument> skills = await controller.GetSkillFreshnessAsync("/repo");

        await Assert.That(diagnostics.IsSuccess).IsTrue();
        await Assert.That(diagnostics.Value.Issues.Single().Message).IsEqualTo("CS0001");
        await Assert.That(tree.IsSuccess).IsTrue();
        await Assert.That(tree.Value.Entries.Length).IsEqualTo(2);
        await Assert.That(worktrees.IsSuccess).IsTrue();
        await Assert.That(worktrees.Value.Worktrees.Single(w => w.IsBare).Branch).IsNull();
        await Assert.That(skills.IsSuccess).IsTrue();
        await Assert.That(skills.Value.Entries.Single().Status).IsEqualTo("changed");

        await Assert.That(client.Queries[0].Kind).IsEqualTo(PanelDataKind.Diagnostics);
        await Assert.That(client.Queries[0].Limit).IsEqualTo(5);
        await Assert.That(client.Queries[1].Path).IsEqualTo("/repo");
    }

    [Test]
    public async Task Queries_FailClosed_OnUnsupportedMalformedAndKindMismatch()
    {
        using var unsupported = new PanelDataController(new ScriptedPanelDataClient(
            _ => HarborClientErrors.UnsupportedResult<PanelDataResult>("QueryPanelDataAsync")));
        Result<DiagnosticsPanelDocument> unsupportedResult = await unsupported.GetDiagnosticsAsync();
        await Assert.That(unsupportedResult.IsFailure).IsTrue();
        await Assert.That(unsupportedResult.Error).Contains(HarborClientErrors.Unsupported);

        using var malformed = new PanelDataController(new ScriptedPanelDataClient(
            query => Result.Success(new PanelDataResult((int)query.Kind, "{not json"))));
        Result<DiagnosticsPanelDocument> malformedResult = await malformed.GetDiagnosticsAsync();
        await Assert.That(malformedResult.IsFailure).IsTrue();

        using var mismatch = new PanelDataController(new ScriptedPanelDataClient(
            _ => Result.Success(new PanelDataResult((int)PanelDataKind.LogsTail, DiagnosticsJson))));
        Result<DiagnosticsPanelDocument> mismatchResult = await mismatch.GetDiagnosticsAsync();
        await Assert.That(mismatchResult.IsFailure).IsTrue();
        await Assert.That(mismatchResult.Error).Contains("kind mismatch");
    }

    [Test]
    public async Task RequestFileTree_UsesPanelDataRole_AndPublishesWorkspaceSnapshot()
    {
        using var controller = new PanelDataController(new ScriptedPanelDataClient(
            query => Result.Success(new PanelDataResult((int)query.Kind, FileTreeJson))));

        var store = HarborAppReducer.CreateStore();
        _ = store.Dispatch(new HarborAppMsg.SetPanelDirectory("file-tree", "/repo"));
        controller.RequestFileTree("file-tree", "/repo", store);

        FileTreeSnapshot snapshot = await WaitForFileTreeAsync(store, "/repo");
        await Assert.That(snapshot.Status).IsEqualTo(AsyncStatus.Success);
        await Assert.That(snapshot.Entries.Length).IsEqualTo(2);
        await Assert.That(snapshot.Entries[0].IsDirectory).IsTrue();
        await Assert.That(snapshot.Entries[0].ChildEntries.Single().Name).IsEqualTo("a.cs");
        await Assert.That(snapshot.Entries[1].IsHidden).IsTrue();
    }

    [Test]
    public async Task RequestFileTree_FallsBackToWorkspaceLoader_WhenRoleUnsupported()
    {
        var fallback = new RecordingFallback();
        using var controller = new PanelDataController(
            new ScriptedPanelDataClient(_ => HarborClientErrors.UnsupportedResult<PanelDataResult>("file-tree")),
            fallback);
        var store = HarborAppReducer.CreateStore();
        _ = store.Dispatch(new HarborAppMsg.SetPanelDirectory("file-tree", "/repo"));

        controller.RequestFileTree("file-tree", "/repo", store);

        await Assert.That(fallback.Requests.Count).IsEqualTo(1);
        await Assert.That(fallback.Requests[0].Directory).IsEqualTo("/repo");
    }

    [Test]
    public async Task HarborClientHost_ExposesPanelDataRole_ForLocalAndRemoteFakes()
    {
        var local = new FakeHarborClient
        {
            PanelDataResponse = new PanelDataResult((int)PanelDataKind.Diagnostics, DiagnosticsJson),
        };
        var remote = new FakeHarborClient
        {
            LastSequence = 4,
            PanelDataResponse = new PanelDataResult((int)PanelDataKind.Diagnostics, DiagnosticsJson),
        };
        using var localHost = new HarborClientHost(local);
        using var remoteHost = new HarborClientHost(remote);

        Result<DiagnosticsPanelDocument> localDoc = await localHost.PanelData.GetDiagnosticsAsync();
        Result<DiagnosticsPanelDocument> remoteDoc = await remoteHost.PanelData.GetDiagnosticsAsync();

        await Assert.That(localDoc.IsSuccess && remoteDoc.IsSuccess).IsTrue();
        await Assert.That(localDoc.Value.Issues.Single().Message).IsEqualTo("CS0001");
        await Assert.That(remoteDoc.Value.Issues.Single().Message).IsEqualTo(localDoc.Value.Issues.Single().Message);
        await Assert.That(remote.PanelQueries.Single().Kind).IsEqualTo(PanelDataKind.Diagnostics);
    }

    private static async Task<FileTreeSnapshot> WaitForFileTreeAsync(HarborUiStore store, string directory)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (store.State.Workspace.FileTreeFor("file-tree", directory).Status
               is AsyncStatus.Idle or AsyncStatus.Loading or AsyncStatus.Refreshing)
        {
            if (cts.IsCancellationRequested)
            {
                throw new TimeoutException("file-tree panel-data load did not settle");
            }

            await Task.Delay(10).ConfigureAwait(false);
        }

        return store.State.Workspace.FileTreeFor("file-tree", directory);
    }

}
