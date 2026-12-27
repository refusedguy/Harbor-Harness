using CSharpFunctionalExtensions;
using Harbor.Tui.CellForge.Mascot;
using Harbor.Tui.CellForge.UiDebug;
using TUnit.Core;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>
///     Kitty/hi-res deterministic debug path: a real Kitty sink is enabled for
///     kitty scenarios, raw PNG placements are captured, and PNG screenshots
///     composite the decoded images instead of falling back to cell art.
/// </summary>
[NotInParallel]
public sealed class UiDebugKittyTests
{
    private static IReadOnlyList<UiDebugSnapshot> Run(UiDebugScenario scenario)
    {
        using var session = new UiDebugSession(scenario);
        Result<IReadOnlyList<UiDebugSnapshot>> result = session.Run();
        return result.IsSuccess
            ? result.Value
            : throw new InvalidOperationException(result.Error);
    }

    [Test]
    public async Task ScenarioParser_ReadsKittyFlag()
    {
        Result<UiDebugScenario> parsed = UiDebugScenarioParser.Parse(
            """{"cols":100,"rows":30,"mascot":"kitty","kitty":true,"steps":[{"op":"frame"}]}""");
        await Assert.That(parsed.IsSuccess).IsTrue();
        await Assert.That(parsed.Value.Kitty).IsTrue();
        await Assert.That(parsed.Value.Mascot).IsEqualTo("kitty");
    }

    [Test]
    public async Task KittyWorkspace_PlacesHiResMascotImageAndCompositesPng()
    {
        UiDebugScenario scenario = new(
            Name: "kitty-workspace",
            Cols: 140,
            Rows: 40,
            ShellPreset: "left",
            Mascot: "kitty",
            MascotCandidate: "portopus",
            MascotState: "idle",
            MascotTick: 1000,
            Kitty: true,
            Steps:
            [
                new UiDebugStep(
                    "history",
                    Messages:
                    [
                        new UiDebugMessage("user", "hello", "u1"),
                        new UiDebugMessage("assistant", "hi there", "a1"),
                    ]),
                new UiDebugStep("frame"),
            ]);

        IReadOnlyList<UiDebugSnapshot> first = Run(scenario);
        UiDebugSnapshot snapshot = first[0];
        await Assert.That(snapshot.Images).IsNotNull();
        await Assert.That(snapshot.Images!.Count).IsGreaterThan(0);

        UiDebugPanel mascotPanel = snapshot.Panels.Single(p => p.Id == MascotPanel.DefaultId && p.Visible);
        UiDebugKittyImage image = snapshot.Images[0];
        await Assert.That(image.Cols).IsGreaterThan(0);
        await Assert.That(image.Rows).IsGreaterThan(0);
        await Assert.That(image.X).IsGreaterThanOrEqualTo(mascotPanel.Rect.X);
        await Assert.That(image.X + image.Cols).IsLessThanOrEqualTo(mascotPanel.Rect.X + mascotPanel.Rect.Width);
        await Assert.That(image.Y).IsGreaterThanOrEqualTo(mascotPanel.Rect.Y);
        await Assert.That(image.Y + image.Rows).IsLessThanOrEqualTo(mascotPanel.Rect.Y + mascotPanel.Rect.Height);

        byte[] png = Convert.FromBase64String(image.PngBase64);
        await Assert.That(png.Length).IsGreaterThan(256);
        await Assert.That(png[0]).IsEqualTo((byte)0x89);
        await Assert.That(png[1]).IsEqualTo((byte)0x50);
        await Assert.That(Harbor.Tui.CellForge.Rendering.Graphics.PngSize(png)).IsNotNull();

        byte[] composed = UiDebugArtifacts.RenderPng(snapshot);
        byte[] cellsOnly = UiDebugArtifacts.RenderPng(snapshot with { Images = null });
        await Assert.That(composed.AsSpan().SequenceEqual(cellsOnly)).IsFalse()
            .Because("the Kitty placement must change the PNG instead of staying on the cell fallback");

        IReadOnlyList<UiDebugSnapshot> second = Run(scenario);
        await Assert.That(second[0].Images![0].PngBase64).IsEqualTo(image.PngBase64);
        byte[] composedAgain = UiDebugArtifacts.RenderPng(second[0]);
        await Assert.That(composed.AsSpan().SequenceEqual(composedAgain)).IsTrue();
        string line = UiDebugSnapshotJson.Serialize(snapshot);
        await Assert.That(line).Contains("\"images\"");
        await Assert.That(line).Contains("\"pngBase64\"");
    }

    [Test]
    public async Task KittyWelcomeStage_PlacesTilesAndCompositesPng()
    {
        UiDebugScenario scenario = new(
            Name: "kitty-welcome",
            Cols: 80,
            Rows: 24,
            Welcome: true,
            WelcomeStage: true,
            WelcomeScene: "auto",
            WelcomeEffects: "full",
            ReducedMotion: true,
            Mascot: "kitty",
            MascotCandidate: "portopus",
            MascotTick: 1000,
            WelcomeTimeMs: 1500,
            Kitty: true,
            Steps: [new UiDebugStep("frame")]);

        IReadOnlyList<UiDebugSnapshot> frames = Run(scenario);
        UiDebugSnapshot snapshot = frames[0];
        await Assert.That(snapshot.Images).IsNotNull();
        await Assert.That(snapshot.Images!.Count).IsGreaterThan(0);
        byte[] composed = UiDebugArtifacts.RenderPng(snapshot);
        byte[] cellsOnly = UiDebugArtifacts.RenderPng(snapshot with { Images = null });
        await Assert.That(composed.AsSpan().SequenceEqual(cellsOnly)).IsFalse();
    }
}
