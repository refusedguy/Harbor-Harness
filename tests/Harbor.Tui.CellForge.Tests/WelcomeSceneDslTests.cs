using CSharpFunctionalExtensions;
using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Capabilities;
using Harbor.Tui.CellForge.Raster;
using Harbor.Tui.CellForge.Raster.Drawing;
using Harbor.Tui.CellForge.Raster.Welcome;
using Harbor.Tui.CellForge.Raster.Welcome.Scenes;
using Harbor.Tui.CellForge.Welcome;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>Declarative welcome-scene DSL parsing, validation and renderer integration.</summary>
[NotInParallel]
public sealed class WelcomeSceneDslTests
{
    private const string FullDocument = """
    {
      "version": 1,
      "scenes": {
        "beacon-heart": {
          "motionScale": 1.5,
          "brightness": 0.9,
          "contrast": 1.1,
          "tint": "#FFD27A",
          "tintStrength": 0.2,
          "reducedMotion": "freeze",
          "palette": {
            "ink": "#08121F",
            "paper": "#E8D9B0",
            "accent": "#F2B84B",
            "colors": { "glow": "#FFD27A" }
          },
          "cel": { "dither": "bayer4", "ditherStrength": 0.4, "bands": 5 },
          "keepOut": [
            { "x": 0.1, "y": 0.2, "width": 0.3, "height": 0.1 },
            { "x": 10, "y": 10, "width": 20, "height": 20, "space": "pixels" }
          ],
          "background": [
            {
              "kind": "ditherBand", "x": 0, "y": 0, "width": 1, "height": 1,
              "from": "$ink", "to": "$glow", "bands": 4, "direction": "horizontal",
              "dither": "none", "ditherStrength": 0.1
            },
            {
              "kind": "stipple", "x": 0.1, "y": 0.1, "width": 0.2, "height": 0.2,
              "color": "$accent", "density": 0.4
            }
          ],
          "elements": [
            { "kind": "rect", "x": 0.1, "y": 0.1, "width": 0.2, "height": 0.1, "color": "#112233", "opacity": 0.5, "cornerRadius": 3 },
            { "kind": "ellipse", "cx": 0.5, "cy": 0.5, "rx": 0.1, "ry": 0.05, "color": "$paper", "strokeWidth": 2 },
            { "kind": "circle", "cx": 0.5, "cy": 0.5, "r": 0.05, "color": "#fff" },
            { "kind": "polygon", "points": [[0.1, 0.1], [0.2, 0.1], [0.15, 0.2]], "color": "$glow", "strokeWidth": 1.5 },
            { "kind": "polyline", "points": [[0, 0], [0.1, 0.1]], "color": "$ink", "strokeWidth": 1 },
            { "kind": "line", "x1": 0, "y1": 0, "x2": 0.5, "y2": 0.5, "color": "$accent" },
            {
              "kind": "circle", "cx": 0.2, "cy": 0.2, "r": 0.05, "color": "$paper",
              "motion": { "kind": "drift", "amplitudeX": 0.01, "amplitudeY": 0.02, "frequencyHz": 0.1, "phase": 0.5 },
              "reducedMotion": "hide"
            }
          ]
        }
      }
    }
    """;

    [Before(Test)]
    public void ResetGlobals()
    {
        WelcomeSceneDsls.Reset();
        WelcomeSceneTunings.Configure(null);
    }

    [After(Test)]
    public void RestoreGlobals()
    {
        WelcomeSceneDsls.Reset();
        WelcomeSceneTunings.Configure(null);
    }

    private static WelcomeSceneFrame Frame(long timeMs = 0, bool reducedMotion = false) => new(
        timeMs,
        reducedMotion,
        new RgbColor(0x10, 0x20, 0x30),
        new RgbColor(0xE0, 0xD0, 0xB0),
        new RgbColor(0xF2, 0xB8, 0x4B),
        150,
        40,
        MascotCandidateId.BeaconBuoy,
        MascotVisualState.Idle,
        MascotArtStyles.Default,
        new WelcomeLayerIntensities());

    private static WelcomeSceneDslDocument Configure(string json)
    {
        Result<WelcomeSceneDslDocument> parsed = WelcomeSceneDslParser.Parse(json);
        if (parsed.IsFailure)
        {
            throw new InvalidOperationException(parsed.Error);
        }

        WelcomeSceneDsls.Configure(parsed.Value.Scenes);
        WelcomeSceneTunings.Configure(parsed.Value.Tunings);
        return parsed.Value;
    }

    [Test]
    public async Task Parser_VersionedDocument_ParsesAllConstructs()
    {
        Result<WelcomeSceneDslDocument> parsed = WelcomeSceneDslParser.Parse(FullDocument);
        await Assert.That(parsed.IsSuccess).IsTrue();
        WelcomeSceneDslDocument document = parsed.Value;
        await Assert.That(document.Version).IsEqualTo(1);
        await Assert.That(document.Warnings.Count).IsEqualTo(0);
        await Assert.That(document.Scenes.Count).IsEqualTo(1);

        WelcomeSceneDslScene scene = document.Scenes[WelcomeSceneId.BeaconHeart];
        await Assert.That(scene.Tuning.MotionScale).IsEqualTo(1.5f);
        await Assert.That(scene.Tuning.Brightness).IsEqualTo(0.9f);
        await Assert.That(scene.Tuning.Contrast).IsEqualTo(1.1f);
        await Assert.That(scene.Tuning.TintStrength).IsEqualTo(0.2f);
        await Assert.That(scene.Tuning.TintRgb).IsEqualTo(0xFFD27Au);
        await Assert.That(scene.ReducedMotion).IsEqualTo(WelcomeSceneDslReducedMotion.Freeze);
        await Assert.That(scene.Palette?.Ink).IsEqualTo(0xFF08121Fu);
        await Assert.That(scene.Palette?.Colors?["glow"]).IsEqualTo(0xFFFFD27Au);
        await Assert.That(scene.Cel?.Bands).IsEqualTo(5);
        await Assert.That(scene.Cel?.Dither).IsEqualTo(WelcomeSceneDslDither.Bayer4);
        await Assert.That(scene.Cel?.DitherStrength).IsEqualTo(0.4f);
        await Assert.That(scene.KeepOut?.Count).IsEqualTo(2);
        await Assert.That(scene.KeepOut![1].Space).IsEqualTo(WelcomeSceneDslSpace.Pixels);
        await Assert.That(scene.Background?.Count).IsEqualTo(2);
        await Assert.That(scene.Elements?.Count).IsEqualTo(7);

        WelcomeSceneDslElement band = scene.Background![0];
        await Assert.That(band.Kind).IsEqualTo(WelcomeSceneDslElementKind.DitherBand);
        await Assert.That(band.UsesGradient).IsTrue();
        await Assert.That(band.Bands).IsEqualTo(4);
        await Assert.That(band.Direction).IsEqualTo(WelcomeSceneDslBandDirection.Horizontal);
        await Assert.That(band.Dither).IsEqualTo(WelcomeSceneDslDither.None);
        await Assert.That(band.From.PaletteToken).IsEqualTo("ink");
        await Assert.That(band.To.PaletteToken).IsEqualTo("glow");

        WelcomeSceneDslElement rect = scene.Elements![0];
        await Assert.That(rect.CornerRadius).IsEqualTo(3f);
        await Assert.That(rect.Opacity).IsEqualTo(0.5f);
        WelcomeSceneDslElement moving = scene.Elements[6];
        await Assert.That(moving.Motion?.Kind).IsEqualTo(WelcomeSceneDslMotionKind.Drift);
        await Assert.That(moving.Motion?.AmplitudeY).IsEqualTo(0.02f);
        await Assert.That(moving.ReducedMotion).IsEqualTo(WelcomeSceneDslElementReducedMotion.Hide);
    }

    [Test]
    public async Task Parser_LegacyTuningDocument_RemainsCompatible()
    {
        const string legacy = """
        {
          "scenes": {
            "beacon-heart": { "motionScale": "1.5", "brightness": 3, "tint": "#FFD27A", "unknownLegacyField": true },
            "nowhere": { "motionScale": 2 }
          }
        }
        """;
        Result<WelcomeSceneDslDocument> parsed = WelcomeSceneDslParser.Parse(legacy);
        await Assert.That(parsed.IsSuccess).IsTrue();
        await Assert.That(parsed.Value.Version).IsEqualTo(0);
        WelcomeSceneDslScene scene = parsed.Value.Scenes[WelcomeSceneId.BeaconHeart];
        await Assert.That(scene.Tuning.MotionScale).IsEqualTo(1.5f);
        await Assert.That(scene.Tuning.Brightness).IsEqualTo(2f);
        await Assert.That(scene.Tuning.TintRgb).IsEqualTo(0xFFD27Au);
        await Assert.That(scene.HasDeclarativeContent).IsFalse();

        const string flat = """{ "hermit-signal": { "motionScale": 1.5 } }""";
        Result<WelcomeSceneDslDocument> flatParsed = WelcomeSceneDslParser.Parse(flat);
        await Assert.That(flatParsed.IsSuccess).IsTrue();
        await Assert.That(flatParsed.Value.Scenes[WelcomeSceneId.HermitSignal].Tuning.MotionScale).IsEqualTo(1.5f);
    }

    [Test]
    public async Task Parser_UnknownFields_AreStrictByDefault_AndConfigurable()
    {
        const string unknown = """
        {
          "version": 1,
          "scenes": {
            "beacon-heart": {
              "elements": [
                { "kind": "rect", "x": 0, "y": 0, "width": 1, "height": 1, "color": "#fff", "typo": 1 }
              ]
            }
          }
        }
        """;
        Result<WelcomeSceneDslDocument> strict = WelcomeSceneDslParser.Parse(unknown);
        await Assert.That(strict.IsFailure).IsTrue();
        await Assert.That(strict.Error).Contains("unknown field 'typo'");
        await Assert.That(strict.Error).Contains("scenes.beacon-heart.elements[0]");

        string warnJson = unknown.Replace("\"version\": 1,", "\"version\": 1, \"unknownFields\": \"warn\",", StringComparison.Ordinal);
        Result<WelcomeSceneDslDocument> warn = WelcomeSceneDslParser.Parse(warnJson);
        await Assert.That(warn.IsSuccess).IsTrue();
        await Assert.That(warn.Value.Warnings.Count).IsEqualTo(1);
        await Assert.That(warn.Value.Warnings[0]).Contains("typo");

        string ignoreJson = unknown.Replace("\"version\": 1,", "\"version\": 1, \"unknownFields\": \"ignore\",", StringComparison.Ordinal);
        Result<WelcomeSceneDslDocument> ignore = WelcomeSceneDslParser.Parse(ignoreJson);
        await Assert.That(ignore.IsSuccess).IsTrue();
        await Assert.That(ignore.Value.Warnings.Count).IsEqualTo(0);
    }

    [Test]
    public async Task Parser_ValidationFailures_HaveClearMessages()
    {
        (string Json, string Expected)[] cases =
        [
            ("""{"version":2,"scenes":{}}""", "unsupported schema version 2"),
            ("""{"version":1}""", "requires a 'scenes' object"),
            ("""{"version":1,"scenes":{"beacon-heart":{"unknownField":1}}}""", "unknown field 'unknownField'"),
            ("""{"scenes":{"beacon-heart":{"elements":[]}}}""", "requires schema version 1"),
            ("""{"version":1,"scenes":{"nope":{}}}""", "unknown scene 'nope'"),
            ("""{"version":1,"scenes":{"beacon-heart":{"elements":[{"kind":"rect","x":0,"y":0,"width":1,"height":1,"color":"#fff","points":[[0,0]]}]}}}""", "is not valid for kind 'rect'"),
            ("""{"version":1,"scenes":{"beacon-heart":{"elements":[{"kind":"rect","x":2,"y":0,"width":1,"height":1,"color":"#fff"}]}}}""", "between 0 and 1"),
            ("""{"version":1,"scenes":{"beacon-heart":{"elements":[{"kind":"rect","x":0,"y":0,"width":1,"height":1,"color":"#fff","opacity":2}]}}}""", "between 0 and 1"),
            ("""{"version":1,"scenes":{"beacon-heart":{"elements":[{"kind":"polygon","points":[[0,0]],"color":"#fff"}]}}}""", "at least 3 points"),
            ("""{"version":1,"scenes":{"beacon-heart":{"elements":[{"kind":"ditherBand","x":0,"y":0,"width":1,"height":1}]}}}""", "requires 'colors' or 'from' and 'to'"),
            ("""{"version":1,"scenes":{"beacon-heart":{"elements":[{"kind":"circle","cx":0.5,"cy":0.5,"r":0.1,"color":"$missing"}]}}}""", "unknown palette color '$missing'"),
            ("""{"version":1,"scenes":{"beacon-heart":{"palette":{"ink":"$other"},"elements":[]}}}""", "literal color"),
            ("""{"version":1,"scenes":{"beacon-heart":{"elements":[{"kind":"circle","cx":0.5,"cy":0.5,"r":0.1,"color":"#00ff00","motion":{"kind":"drift","frequencyHz":0.5}}]}}}""", "amplitudeX or amplitudeY"),
            ("""{"version":1,"scenes":{"beacon-heart":{"elements":[{"kind":"circle","cx":0.5,"cy":0.5,"r":0.1,"color":"#00ff00","motion":{"kind":"pulse"}}]}}}""", "requires 'frequencyHz'"),
        ];

        foreach ((string json, string expected) in cases)
        {
            Result<WelcomeSceneDslDocument> parsed = WelcomeSceneDslParser.Parse(json);
            await Assert.That(parsed.IsFailure).IsTrue().Because(json);
            await Assert.That(parsed.Error).Contains(expected).Because(json + " -> " + parsed.Error);
        }
    }

    [Test]
    public async Task Renderers_RenderBeaconHeartConcurrently_WithIndependentScratch()
    {
        Configure("""{"version":1,"scenes":{"beacon-heart":{"elements":[]}}}""");
        Task[] tasks = Enumerable.Range(0, 6).Select(i => Task.Run(() =>
        {
            var renderer = new WelcomeSceneRenderer();
            int width = i % 2 == 0 ? 320 : 1120;
            int height = i % 2 == 0 ? 144 : 280;
            var canvas = new Canvas(width, height);
            for (int frame = 0; frame < 8; frame++)
            {
                renderer.Render(canvas, WelcomeSceneId.BeaconHeart, Frame(frame * 17, reducedMotion: false));
            }
        })).ToArray();

        await Task.WhenAll(tasks);
    }

    [Test]
    public async Task Renderer_WithoutDsl_MatchesBuiltInScene()
    {
        var frame = Frame();
        var direct = new Canvas(320, 180);
        new BeaconHeartScene().Draw(direct, frame);
        var throughRenderer = new Canvas(320, 180);
        new WelcomeSceneRenderer().Render(throughRenderer, WelcomeSceneId.BeaconHeart, frame);
        await Assert.That(throughRenderer.ComputeHash()).IsEqualTo(direct.ComputeHash());
    }

    [Test]
    public async Task Renderer_Overlay_PreservesKeepOutAndMascot_AndPaintsSafeArea()
    {
        var frame = Frame();
        var baseline = new Canvas(320, 180);
        new BeaconHeartScene().Draw(baseline, frame);

        Configure("""
        {
          "version": 1,
          "scenes": {
            "beacon-heart": {
              "elements": [
                { "kind": "rect", "x": 0, "y": 0, "width": 1, "height": 1, "color": "#FF00FF" }
              ]
            }
          }
        }
        """);
        var canvas = new Canvas(320, 180);
        new WelcomeSceneRenderer().Render(canvas, WelcomeSceneId.BeaconHeart, frame);

        await Assert.That(canvas.GetPixel(0, 0)).IsEqualTo(0xFFFF00FFu);
        await Assert.That(canvas.GetPixel(160, 137)).IsEqualTo(baseline.GetPixel(160, 137));
        await Assert.That(canvas.GetPixel(240, 80)).IsEqualTo(baseline.GetPixel(240, 80));
    }

    [Test]
    public async Task Renderer_BackgroundAndElements_PaintInOrderWithOpacity()
    {
        Configure("""
        {
          "version": 1,
          "scenes": {
            "beacon-heart": {
              "background": [
                { "kind": "rect", "x": 0, "y": 0, "width": 1, "height": 1, "color": "#FF0000" }
              ],
              "elements": [
                { "kind": "rect", "x": 0, "y": 0, "width": 0.1, "height": 0.1, "color": "#0000FF", "opacity": 0.5 }
              ]
            }
          }
        }
        """);
        var canvas = new Canvas(320, 180);
        new WelcomeSceneRenderer().Render(canvas, WelcomeSceneId.BeaconHeart, Frame());

        uint expected = Blend.Over(0xFFFF0000u, 0x80000000u | 0x0000FFu);
        await Assert.That(canvas.GetPixel(0, 0)).IsEqualTo(expected);
        await Assert.That(canvas.GetPixel(310, 5)).IsEqualTo(0xFFFF0000u);
    }

    [Test]
    public async Task Renderer_ExtraKeepOut_ProtectsDeclaredRect()
    {
        var frame = Frame();
        var baseline = new Canvas(320, 180);
        new BeaconHeartScene().Draw(baseline, frame);

        Configure("""
        {
          "version": 1,
          "scenes": {
            "beacon-heart": {
              "keepOut": [ { "x": 0, "y": 0, "width": 0.25, "height": 0.25 } ],
              "elements": [
                { "kind": "rect", "x": 0, "y": 0, "width": 1, "height": 1, "color": "#FFFFFF" }
              ]
            }
          }
        }
        """);
        var canvas = new Canvas(320, 180);
        new WelcomeSceneRenderer().Render(canvas, WelcomeSceneId.BeaconHeart, frame);

        await Assert.That(canvas.GetPixel(0, 0)).IsEqualTo(baseline.GetPixel(0, 0));
        await Assert.That(canvas.GetPixel(100, 100)).IsEqualTo(0xFFFFFFFFu);
    }

    [Test]
    public async Task Renderer_ReducedMotion_FreezesDriftUnlessAnimateRequested()
    {
        const string moving = """
        {
          "version": 1,
          "scenes": {
            "beacon-heart": {
              "elements": [
                {
                  "kind": "rect", "x": 0.1, "y": 0.1, "width": 0.2, "height": 0.2, "color": "#00FF00",
                  "motion": { "kind": "drift", "amplitudeX": 0.05, "amplitudeY": 0.02, "frequencyHz": 0.5 }
                }
              ]
            }
          }
        }
        """;
        Configure(moving);
        var renderer = new WelcomeSceneRenderer();
        var a = new Canvas(320, 180);
        var b = new Canvas(320, 180);
        renderer.Render(a, WelcomeSceneId.BeaconHeart, Frame(0, reducedMotion: false));
        renderer.Render(b, WelcomeSceneId.BeaconHeart, Frame(1000, reducedMotion: false));
        await Assert.That(a.ComputeHash()).IsNotEqualTo(b.ComputeHash());

        var frozenA = new Canvas(320, 180);
        var frozenB = new Canvas(320, 180);
        renderer.Render(frozenA, WelcomeSceneId.BeaconHeart, Frame(0, reducedMotion: true));
        renderer.Render(frozenB, WelcomeSceneId.BeaconHeart, Frame(1000, reducedMotion: true));
        await Assert.That(frozenA.ComputeHash()).IsEqualTo(frozenB.ComputeHash());

        Configure(moving.Replace("\"motion\"", "\"reducedMotion\": \"animate\", \"motion\"", StringComparison.Ordinal));
        var animatedA = new Canvas(320, 180);
        var animatedB = new Canvas(320, 180);
        renderer.Render(animatedA, WelcomeSceneId.BeaconHeart, Frame(0, reducedMotion: true));
        renderer.Render(animatedB, WelcomeSceneId.BeaconHeart, Frame(1000, reducedMotion: true));
        await Assert.That(animatedA.ComputeHash()).IsNotEqualTo(animatedB.ComputeHash());
    }

    [Test]
    public async Task Renderer_AllElementKinds_RenderAndSteadyStateAllocatesNothing()
    {
        Configure("""
        {
          "version": 1,
          "scenes": {
            "beacon-heart": {
              "palette": { "ink": "#08121F", "paper": "#E8D9B0", "accent": "#F2B84B", "colors": { "glow": "#FFD27A" } },
              "cel": { "dither": "bayer4", "ditherStrength": 0.4, "bands": 5 },
              "background": [
                { "kind": "ditherBand", "x": 0, "y": 0, "width": 1, "height": 0.5, "from": "$ink", "to": "$glow" },
                { "kind": "stipple", "x": 0, "y": 0.5, "width": 0.4, "height": 0.2, "color": "$accent", "density": 0.5 }
              ],
              "elements": [
                { "kind": "rect", "x": 0.05, "y": 0.05, "width": 0.2, "height": 0.1, "color": "$glow", "cornerRadius": 4 },
                { "kind": "rect", "x": 0.3, "y": 0.05, "width": 0.1, "height": 0.1, "color": "$paper", "strokeWidth": 2 },
                { "kind": "ellipse", "cx": 0.55, "cy": 0.1, "rx": 0.06, "ry": 0.03, "color": "$paper", "strokeWidth": 2 },
                { "kind": "circle", "cx": 0.7, "cy": 0.1, "r": 0.03, "color": "$accent" },
                { "kind": "polygon", "points": [[0.05, 0.2], [0.12, 0.2], [0.08, 0.28]], "color": "$glow" },
                { "kind": "polyline", "points": [[0.2, 0.2], [0.25, 0.25], [0.3, 0.2]], "color": "$paper", "strokeWidth": 1.5 },
                { "kind": "line", "x1": 0.35, "y1": 0.2, "x2": 0.45, "y2": 0.25, "color": "$accent", "strokeWidth": 1 }
              ]
            }
          }
        }
        """);
        var renderer = new WelcomeSceneRenderer();
        var frame = Frame();
        var canvas = new Canvas(320, 180);
        renderer.Render(canvas, WelcomeSceneId.BeaconHeart, frame);
        var baseline = new Canvas(320, 180);
        new BeaconHeartScene().Draw(baseline, frame);
        await Assert.That(canvas.ComputeHash()).IsNotEqualTo(baseline.ComputeHash());

        for (int i = 0; i < 20; i++)
        {
            renderer.Render(canvas, WelcomeSceneId.BeaconHeart, frame);
        }

        GC.WaitForPendingFinalizers();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 20; i++)
        {
            renderer.Render(canvas, WelcomeSceneId.BeaconHeart, frame);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        await Assert.That(allocated).IsEqualTo(0);
    }
}
