using Harbor.Application.Configuration;

namespace Harbor.Config.Tests;

public sealed class MascotPackTests
{
    private static string FindRepoFile(params string[] relativeParts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Harbor.slnx")))
            {
                return Path.Combine(new[] { dir.FullName }.Concat(relativeParts).ToArray());
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("repository root not found");
    }

    [Test]
    public async Task DemoFixture_ParsesSdfPrimitivesSceneAndMultipleLocales()
    {
        string path = FindRepoFile("samples", "mascots", "custom-demo.json");
        var loaded = MascotPackLoader.LoadFile(path);

        await Assert.That(loaded.IsSuccess).IsTrue();
        MascotPackConfig pack = loaded.Value;
        await Assert.That(pack.Id).IsEqualTo("custom-demo");
        await Assert.That(pack.Name).IsEqualTo("Harbor Otter Engineer");
        await Assert.That(pack.FooterGlyphs.Count).IsEqualTo(2);
        await Assert.That(pack.SdfModel).IsNotNull();
        await Assert.That(pack.SdfModel!.Primitives.Count).IsEqualTo(24);
        await Assert.That(pack.SdfModel.Scene.Water).IsTrue();
        await Assert.That(pack.SdfModel.Scene.Scale).IsEqualTo(1f);
        await Assert.That(pack.Quips.ContainsKey("en")).IsTrue();
        await Assert.That(pack.Quips.ContainsKey("ru")).IsTrue();
        await Assert.That(pack.Quips["en"].ContainsKey("tooledit")).IsTrue();
        await Assert.That(pack.Quips["ru"].ContainsKey("dealwithit")).IsTrue();
    }

    [Test]
    public async Task VariantFixtures_ParseAsBoundedSdfPacksWithQuips()
    {
        string[] names = ["lantern-owl", "coral-crab"];
        foreach (string name in names)
        {
            string path = FindRepoFile("samples", "mascots", $"{name}.json");
            var loaded = MascotPackLoader.LoadFile(path);

            await Assert.That(loaded.IsSuccess).IsTrue().Because($"{name}: {loaded.Error}");
            MascotPackConfig pack = loaded.Value;
            await Assert.That(pack.Id).IsEqualTo(name);
            await Assert.That(pack.SdfModel).IsNotNull();
            await Assert.That(pack.SdfModel!.Primitives.Count).IsEqualTo(24);
            await Assert.That(pack.Quips.ContainsKey("en")).IsTrue();
            await Assert.That(pack.Quips.ContainsKey("ru")).IsTrue();
            await Assert.That(pack.Quips["ru"].ContainsKey("subagents")).IsTrue();
        }
    }

    [Test]
    public async Task PixelDemoFixture_ParsesPaletteGridFrames()
    {
        string path = FindRepoFile("samples", "mascots", "custom-pixel-demo.json");
        var loaded = MascotPackLoader.LoadFile(path);

        await Assert.That(loaded.IsSuccess).IsTrue();
        MascotPackConfig pack = loaded.Value;
        await Assert.That(pack.Id).IsEqualTo("custom-pixel-demo");
        await Assert.That(pack.Name).IsEqualTo("Captain Whale Pixel");
        await Assert.That(pack.States.Count).IsEqualTo(9);
        await Assert.That(pack.States["idle"].Fps).IsEqualTo(3);
        await Assert.That(pack.States["idle"].Frames.Count).IsEqualTo(2);
        await Assert.That(pack.States.ContainsKey("boop")).IsTrue();
        await Assert.That(pack.Palette.Symbols.ContainsKey("y")).IsTrue();
        MascotFrameConfig frame = pack.States["idle"].Frames[0];
        await Assert.That(frame.Lines.Count).IsEqualTo(12);
        await Assert.That(frame.Colors["y"]).IsEqualTo("#F59E0B");
        await Assert.That(frame.Lines[0].StartsWith(' ')).IsTrue();
    }

    [Test]
    public async Task Parser_ValidatesSdfColorsBoundsAndScene()
    {
        const string ok = """
            {
              "name": "Sdf Cat",
              "sdfPrimitives": [
                { "kind": "sphere", "x": 0.1, "y": 0.2, "z": 0.3, "r1": 0.4, "color": "#FF8800", "visibleInState": "tool-edit" },
                { "kind": "capsule", "x": -0.1, "x2": 0.2, "y2": 0.4, "r1": 0.1, "r": 0.25, "g": 0.5, "b": 0.75, "gloss": 32, "pulse": 0.1 }
              ],
              "scene": { "water": false, "particles": false, "scale": 1.5, "offsetY": -0.25 }
            }
            """;
        var parsed = MascotPackParser.Parse(ok, "sdf-cat");
        await Assert.That(parsed.IsSuccess).IsTrue();
        MascotSdfModelConfig model = parsed.Value.SdfModel!;
        await Assert.That(model.Primitives.Count).IsEqualTo(2);
        await Assert.That(model.Primitives[0].Kind).IsEqualTo("sphere");
        await Assert.That(model.Primitives[0].VisibleInState).IsEqualTo("tooledit");
        await Assert.That(model.Primitives[0].ColorR).IsGreaterThan(0.99f);
        await Assert.That(model.Primitives[1].ColorG).IsEqualTo(0.5f);
        await Assert.That(model.Scene.Water).IsFalse();
        await Assert.That(model.Scene.OffsetY).IsEqualTo(-0.25f);
    }

    [Test]
    public async Task Parser_RejectsSdfLimitsUnknownKindAndBadColors()
    {
        string over = string.Join(",", Enumerable.Repeat("{\"kind\":\"sphere\",\"r1\":0.2}", MascotPackLimits.MaxSdfPrimitives + 1));
        var overResult = MascotPackParser.Parse("{\"name\":\"Too many\",\"sdfPrimitives\":[" + over + "]}", "over");
        await Assert.That(overResult.IsFailure).IsTrue();
        await Assert.That(overResult.Error).Contains("sdfPrimitives exceeds");

        const string unknownKind = """{"name":"Bad","sdfPrimitives":[{"kind":"pyramid"}]}""";
        var kindResult = MascotPackParser.Parse(unknownKind, "kind");
        await Assert.That(kindResult.IsFailure).IsTrue();
        await Assert.That(kindResult.Error).Contains("unknown kind");

        const string badHex = """{"name":"Bad","sdfPrimitives":[{"kind":"sphere","color":"orange"}]}""";
        var hexResult = MascotPackParser.Parse(badHex, "hex");
        await Assert.That(hexResult.IsFailure).IsTrue();
        await Assert.That(hexResult.Error).Contains("#RRGGBB");

        const string outOfRange = """{"name":"Bad","sdfPrimitives":[{"kind":"sphere","x":99}]}""";
        var boundsResult = MascotPackParser.Parse(outOfRange, "bounds");
        await Assert.That(boundsResult.IsFailure).IsTrue();
        await Assert.That(boundsResult.Error).Contains("between");

        const string nan = """{"name":"Bad","sdfPrimitives":[{"kind":"sphere","x":1e999}]}""";
        var nanResult = MascotPackParser.Parse(nan, "nan");
        await Assert.That(nanResult.IsFailure).IsTrue();

        const string mixedColor = """{"name":"Bad","sdfPrimitives":[{"kind":"sphere","color":"#FFFFFF","r":1}]}""";
        var mixedResult = MascotPackParser.Parse(mixedColor, "mixed");
        await Assert.That(mixedResult.IsFailure).IsTrue();
    }

    [Test]
    public async Task Parser_RejectsGridSymbolMissingFromPalette()
    {
        const string json = """
            {
              "name": "Bad Pixel",
              "palette": { "x": "#FF0000" },
              "states": { "idle": { "frames": [ { "grid": ["x?"] } ] } }
            }
            """;
        var result = MascotPackParser.Parse(json, "bad-pixel");
        await Assert.That(result.IsFailure).IsTrue();
        await Assert.That(result.Error).Contains("missing from palette");
    }

    [Test]
    public async Task PresetWithPaletteAndLightOverrides_Parses()
    {
        const string json = """
            {
              "schemaVersion": 1,
              "name": "Blue Seal",
              "footerGlyphs": ["( •ᴥ• )"],
              "preset": "seal",
              "palette": { "primary": "#112233", "accent": "#445566", "body": "#778899" },
              "light": { "direction": "top-right", "intensity": 0.25 }
            }
            """;
        var result = MascotPackParser.Parse(json, "blue-seal");

        await Assert.That(result.IsSuccess).IsTrue();
        MascotPackConfig pack = result.Value;
        await Assert.That(pack.Preset).IsEqualTo("seal");
        await Assert.That(pack.Palette.Primary).IsEqualTo("#112233");
        await Assert.That(pack.Light.Direction).IsEqualTo("top-right");
        await Assert.That(pack.Light.Intensity).IsEqualTo(0.25);
    }

    [Test]
    public async Task Parser_RejectsFrameCountOverLimit()
    {
        string frames = string.Join(",", Enumerable.Repeat("{\"lines\":[\"##\"]}", MascotPackLimits.MaxFramesPerState + 1));
        string json = "{\"name\":\"Too many\",\"footerGlyphs\":[\"x\"],\"states\":{\"idle\":{\"frames\":[" + frames + "]}}}";

        var result = MascotPackParser.Parse(json, "too-many");

        await Assert.That(result.IsFailure).IsTrue();
        await Assert.That(result.Error).Contains("frames");
    }

    [Test]
    public async Task Parser_RejectsOversizedStringAndFile()
    {
        string longName = new('x', MascotPackLimits.MaxNameLength + 1);
        string json = "{\"name\":\"" + longName + "\",\"preset\":\"seal\"}";
        var nameResult = MascotPackParser.Parse(json, "long");
        await Assert.That(nameResult.IsFailure).IsTrue();

        string oversized = new string(' ', MascotPackLimits.MaxFileBytes + 1);
        var fileResult = MascotPackParser.Parse(oversized, "big");
        await Assert.That(fileResult.IsFailure).IsTrue();
        await Assert.That(fileResult.Error).Contains("exceeds");
    }

    [Test]
    public async Task Parser_RejectsUnknownStateAndBadColor()
    {
        string badState = """{"name":"Bad","preset":"seal","states":{"dance":{"frames":[{"lines":["x"]}]}}}""";
        var stateResult = MascotPackParser.Parse(badState, "bad-state");
        await Assert.That(stateResult.IsFailure).IsTrue();
        await Assert.That(stateResult.Error).Contains("unknown state");

        string badColor = """{"name":"Bad","states":{"idle":{"frames":[{"lines":["x"],"colors":{"x":"blue"}}]}}}""";
        var colorResult = MascotPackParser.Parse(badColor, "bad-color");
        await Assert.That(colorResult.IsFailure).IsTrue();
        await Assert.That(colorResult.Error).Contains("#RRGGBB");
    }

    [Test]
    public async Task Loader_ReportsInvalidFilesWithoutHidingValidOnes()
    {
        string dir = Path.Combine(Path.GetTempPath(), "harbor-mascots-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "good.json"), """{"name":"Good","preset":"seal"}""");
            File.WriteAllText(Path.Combine(dir, "bad.json"), """{"name":"","states":{}}""");

            var loaded = MascotPackLoader.LoadDirectory(dir);

            await Assert.That(loaded.IsSuccess).IsTrue();
            await Assert.That(loaded.Value.Packs.Count).IsEqualTo(1);
            await Assert.That(loaded.Value.Packs[0].Id).IsEqualTo("good");
            await Assert.That(loaded.Value.Errors.Count).IsEqualTo(1);
            await Assert.That(loaded.Value.Errors[0]).Contains("bad.json");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task UserSettings_QuipAndMascotPackFieldsRoundTrip()
    {
        var settings = new UserSettings
        {
            Mascot = MascotDisplay.ThreeD,
            Quips = QuipsDisplay.RuMemes,
            QuipLocale = "es",
            MascotPack = "custom-demo",
            MascotCandidate = "custom:custom-demo",
        };

        var validation = settings.Validate();
        await Assert.That(validation.IsSuccess).IsTrue();
        UserSettingsRaw raw = UserSettingsRaw.FromSettings(settings);
        await Assert.That(raw.ToSettings()).IsEqualTo(settings);
        await Assert.That(settings.QuipLocale).IsEqualTo("es");
    }
}
