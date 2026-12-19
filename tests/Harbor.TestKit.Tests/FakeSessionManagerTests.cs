using CSharpFunctionalExtensions;
using Harbor.Abstractions.Models;
using Harbor.Ui.Framework.Sessions;

namespace Harbor.TestKit.Tests;

/// <summary>
///     The shared <see cref="FakeSessionManager" />. Four nested clones had
///     drifted apart (dictionary lookup vs active-only, status source,
///     gateway derivation, settable lifecycle results); these tests pin each
///     configured variant the clones exhibited.
/// </summary>
public class FakeSessionManagerTests
{
    private static Session Sess(string id, string title = "Main") =>
        Session.Create("/repo", "code", "kilocode", "kilo-auto", title) with { Id = id };

    [Test]
    public async Task Dictionary_Lookup_Returns_Registered_Context_And_Status()
    {
        var fake = new FakeSessionManager();
        SessionContext ctx = fake.AddContext(Sess("s1"), SessionStatus.Working);

        await Assert.That(ReferenceEquals(fake.GetContext("s1"), ctx)).IsTrue();
        await Assert.That(fake.GetContext("missing")).IsNull();
        await Assert.That(fake.GetStatus("s1")).IsEqualTo(SessionStatus.Working);
        await Assert.That(fake.GetStatus("missing")).IsEqualTo(SessionStatus.Idle);
    }

    [Test]
    public async Task Active_Context_Is_The_Fallback_For_GetContext()
    {
        var fake = new FakeSessionManager { ActiveContext = new SessionContext(Sess("a")) };

        await Assert.That(ReferenceEquals(fake.GetContext("a"), fake.ActiveContext)).IsTrue();
        await Assert.That(fake.GetContext("b")).IsNull();
        await Assert.That(fake.Active?.Id).IsEqualTo("a");
    }

    [Test]
    public async Task Open_Records_Session_Ids()
    {
        var fake = new FakeSessionManager();

        await Assert.That(await fake.OpenSessionAsync("s1")).IsTrue();
        await Assert.That(await fake.OpenPanelSessionAsync("s2")).IsTrue();
        await Assert.That(fake.Opened).IsEquivalentTo(new[] { "s1", "s2" });
    }

    [Test]
    public async Task New_And_Branch_Return_Settable_Results_And_Record_Calls()
    {
        var fake = new FakeSessionManager
        {
            NewSessionResult = Result.Success(Sess("new")),
            BranchResult = Result.Success(Sess("branch")),
        };

        Result<Session> created = await fake.NewSessionAsync();
        Result<Session> branched = await fake.BranchActiveAsync();

        await Assert.That(created.IsSuccess).IsTrue();
        await Assert.That(created.Value.Id).IsEqualTo("new");
        await Assert.That(branched.Value.Id).IsEqualTo("branch");
        await Assert.That(fake.NewSessionCalled).IsTrue();
        await Assert.That(fake.BranchCalled).IsTrue();
    }

    [Test]
    public async Task Lifecycle_Defaults_Fail_And_Delete_Rename_Follow_The_Option()
    {
        var fake = new FakeSessionManager();
        var succeeding = new FakeSessionManager(deleteRenameSucceed: true);

        await Assert.That((await fake.NewSessionAsync()).IsFailure).IsTrue();
        await Assert.That(await fake.DeleteSessionAsync("s1")).IsFalse();
        await Assert.That(await fake.RenameSessionAsync("s1", "x")).IsFalse();
        await Assert.That(await succeeding.DeleteSessionAsync("s1")).IsTrue();
        await Assert.That(await succeeding.RenameSessionAsync("s1", "x")).IsTrue();
    }

    [Test]
    public async Task Gateway_None_Answers_Unknown_For_Everything()
    {
        var fake = new FakeSessionManager();
        fake.AddContext(Sess("s1") with { GitBranch = "main", GitIsDirty = true });

        await Assert.That(fake.GetDirectory("s1")).IsNull();
        await Assert.That(fake.GetStatusText("s1")).IsNull();
        await Assert.That(fake.GetBranch("s1")).IsNull();
        await Assert.That(fake.GetIsDirty("s1")).IsFalse();
        await Assert.That(fake.GetIsSubagent("s1")).IsNull();
    }

    [Test]
    public async Task Gateway_Context_Derives_Directory_Status_And_Subagent_Only()
    {
        var fake = new FakeSessionManager(FakeSessionManager.GatewayMode.Context);
        fake.AddContext(Sess("s1") with { GitBranch = "main", GitIsDirty = true }, SessionStatus.Working);

        await Assert.That(fake.GetDirectory("s1")).IsEqualTo("/repo");
        await Assert.That(fake.GetStatusText("s1")).IsNotNull();
        await Assert.That(fake.GetBranch("s1")).IsNull();
        await Assert.That(fake.GetIsDirty("s1")).IsFalse();
        await Assert.That(fake.GetIsSubagent("s1")).IsEqualTo(false);
    }

    [Test]
    public async Task Gateway_Full_Derives_Branch_And_Dirty()
    {
        var fake = new FakeSessionManager(FakeSessionManager.GatewayMode.Full);
        fake.AddContext(Sess("s1") with { GitBranch = "feat/x", GitIsDirty = true });

        await Assert.That(fake.GetBranch("s1")).IsEqualTo("feat/x");
        await Assert.That(fake.GetIsDirty("s1")).IsTrue();
        await Assert.That(fake.GetBranch("missing")).IsNull();
        await Assert.That(fake.GetIsDirty("missing")).IsFalse();
    }
}
