using CSharpFunctionalExtensions;
using Harbor.Tui.CellForge.UiDebug;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>UiDebug welcome scene/effects scenario fields, resolved snapshot and deterministic time.</summary>
[NotInParallel]
public sealed class UiDebugWelcomeSceneTests
{
    private static async Task<UiDebugWelcome> RunWelcome(string json)
    {
        Result<UiDebugScenario> parsed = UiDebugScenarioParser.Parse(json);
        await Assert.That(parsed.IsSuccess).IsTrue();
        using var session = new UiDebugSession(parsed.Value);
        Result<IReadOnlyList<UiDebugSnapshot>> result = session.Run();
        await Assert.That(result.IsSuccess).IsTrue();
        UiDebugWelcome welcome = result.Value[0].Welcome ?? throw new InvalidOperationException("missing welcome snapshot");
        string serialized = UiDebugSnapshotJson.Serialize(result.Value[0]);
        await Assert.That(serialized).Contains("\"welcomeScene\"");
        return welcome;
    }

    [Test]
    public async Task PinnedScene_ResolvesInSnapshot()
    {
        UiDebugWelcome welcome = await RunWelcome(
            """{"cols":120,"rows":36,"welcome":true,"welcomeScene":"drowned-keeper","welcomeEffects":"light","lastWelcomeScene":"transmission-01","welcomeTimeMs":1234,"steps":[{"op":"frame"}]}""");
        await Assert.That(welcome.WelcomeScene).IsEqualTo("drowned-keeper");
        await Assert.That(welcome.WelcomeEffects).IsEqualTo("light");
        await Assert.That(welcome.ResolvedScene).IsEqualTo("drowned-keeper");
        await Assert.That(welcome.ResolvedEffects).IsEqualTo("light");
        await Assert.That(welcome.FrameTimeMs).IsEqualTo(1234L);
    }

    [Test]
    public async Task AutoScene_IsDeterministicAndAvoidsLastScene()
    {
        const string json = """{"cols":120,"rows":36,"welcome":true,"mascot":"auto","welcomeScene":"auto","welcomeTimeMs":42,"steps":[{"op":"frame"}]}""";
        UiDebugWelcome first = await RunWelcome(json);
        UiDebugWelcome second = await RunWelcome(json);
        await Assert.That(first.ResolvedScene).IsNotNull();
        await Assert.That(second.ResolvedScene).IsEqualTo(first.ResolvedScene);
        await Assert.That(first.FrameTimeMs).IsEqualTo(42L);

        string avoiding = json.Replace("\"auto\",\"welcomeTimeMs\"", $"\"auto\",\"lastWelcomeScene\":\"{first.ResolvedScene}\",\"welcomeTimeMs\"");
        UiDebugWelcome next = await RunWelcome(avoiding);
        await Assert.That(next.ResolvedScene).IsNotEqualTo(first.ResolvedScene);
    }

    [Test]
    public async Task ReducedMotion_ResolvesEffectsToStatic()
    {
        UiDebugWelcome welcome = await RunWelcome(
            """{"cols":120,"rows":36,"welcome":true,"reducedMotion":true,"welcomeScene":"beacon-heart","welcomeEffects":"full","steps":[{"op":"frame"}]}""");
        await Assert.That(welcome.WelcomeEffects).IsEqualTo("full");
        await Assert.That(welcome.ResolvedEffects).IsEqualTo("static");
        await Assert.That(welcome.ResolvedScene).IsEqualTo("beacon-heart");
    }

    [Test]
    public async Task Defaults_AreAutoFullAndZeroTime()
    {
        Result<UiDebugScenario> parsed = UiDebugScenarioParser.Parse("""{"steps":[{"op":"frame"}]}""");
        await Assert.That(parsed.IsSuccess).IsTrue();
        await Assert.That(parsed.Value.WelcomeScene).IsEqualTo("auto");
        await Assert.That(parsed.Value.WelcomeEffects).IsEqualTo("full");
        await Assert.That(parsed.Value.LastWelcomeScene).IsEqualTo(string.Empty);
        await Assert.That(parsed.Value.WelcomeTimeMs).IsNull();

        UiDebugWelcome welcome = await RunWelcome("""{"welcome":true,"steps":[{"op":"frame"}]}""");
        await Assert.That(welcome.WelcomeScene).IsEqualTo("auto");
        await Assert.That(welcome.WelcomeEffects).IsEqualTo("full");
        await Assert.That(welcome.FrameTimeMs).IsEqualTo(0L);
    }
}
