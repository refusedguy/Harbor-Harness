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
    public async Task DemoFixture_ParsesCustomStatesAndMultipleLocales()
    {
        string path = FindRepoFile("samples", "mascots", "custom-demo.json");
        var loaded = MascotPackLoader.LoadFile(path);

        await Assert.That(loaded.IsSuccess).IsTrue();
        MascotPackConfig pack = loaded.Value;
        await Assert.That(pack.Id).IsEqualTo("custom-demo");
        await Assert.That(pack.Name).IsEqualTo("Harbor Otter");
        await Assert.That(pack.FooterGlyphs.Count).IsEqualTo(2);
        await Assert.That(pack.States.Count).IsEqualTo(9);
        await Assert.That(pack.States.ContainsKey("boop")).IsTrue();
        await Assert.That(pack.States["idle"].Fps).IsEqualTo(3);
        await Assert.That(pack.Quips.ContainsKey("en")).IsTrue();
        await Assert.That(pack.Quips.ContainsKey("ru")).IsTrue();
        await Assert.That(pack.Quips.ContainsKey("es")).IsTrue();
        await Assert.That(pack.Quips["es"].ContainsKey("boop")).IsTrue();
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
        };

        var validation = settings.Validate();
        await Assert.That(validation.IsSuccess).IsTrue();
        UserSettingsRaw raw = UserSettingsRaw.FromSettings(settings);
        await Assert.That(raw.ToSettings()).IsEqualTo(settings);
        await Assert.That(settings.QuipLocale).IsEqualTo("es");
    }
}
