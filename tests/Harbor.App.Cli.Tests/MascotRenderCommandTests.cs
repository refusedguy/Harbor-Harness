using System.Buffers.Binary;
using System.Text.Json;
using Harbor.App.Cli.Commands;
using Harbor.TestKit;
using Harbor.Tui.CellForge.Brand;
using TUnit.Assertions;
using TUnit.Core;

namespace Harbor.App.Cli.Tests;

[NotInParallel]
public sealed class MascotRenderCommandTests
{
    private static string Sample(string name) => RepoPaths.Combine("samples", "mascots", name);

    private static async Task<(int Exit, string Output, string Error)> RunMascot(params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        int exit = await new MascotCommand(output, error).ExecuteAsync(args);
        return (exit, output.ToString(), error.ToString());
    }

    [Test]
    public async Task Render_Portopus_AllStylesKitty_WritesSheetsAndPassingMetrics()
    {
        string dir = NewTempDir();
        try
        {
            var run = await RunMascot("render", "portopus", "--states", "all", "--mode", "kitty", "--style", "all", "--out", dir);
            await Assert.That(run.Exit).IsEqualTo(0);
            await Assert.That(run.Output).Contains("clipped=false");
            await Assert.That(run.Output).Contains("style=cel");
            await Assert.That(run.Output).Contains("style=balatro");
            await Assert.That(run.Output).Contains("style=mix");

            string[] expectedPngs =
            [
                Path.Combine(dir, "portopus-cel.png"),
                Path.Combine(dir, "portopus-balatro.png"),
                Path.Combine(dir, "portopus-mix.png"),
            ];
            foreach (string pngPath in expectedPngs)
            {
                await Assert.That(File.Exists(pngPath)).IsTrue();
                byte[] png = await File.ReadAllBytesAsync(pngPath);
                await Assert.That(png.Length).IsGreaterThan(64);
                await Assert.That(png.AsSpan(0, 8).SequenceEqual(MascotPngEncoder.Signature)).IsTrue();
                await Assert.That(png[12] == (byte)'I' && png[13] == (byte)'H' && png[14] == (byte)'D' && png[15] == (byte)'R').IsTrue();
                int width = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16, 4));
                int height = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20, 4));
                await Assert.That(width).IsGreaterThan(200);
                await Assert.That(height).IsGreaterThan(200);
            }

            string jsonPath = Path.Combine(dir, "portopus-all.json");
            await Assert.That(File.Exists(jsonPath)).IsTrue();
            using JsonDocument document = JsonDocument.Parse(await File.ReadAllTextAsync(jsonPath));
            JsonElement root = document.RootElement;
            await Assert.That(root.GetProperty("pack").GetString()).IsEqualTo("portopus");
            await Assert.That(root.GetProperty("style").GetString()).IsEqualTo("all");
            await Assert.That(root.GetProperty("mode").GetString()).IsEqualTo("kitty");
            await Assert.That(root.GetProperty("backgroundRgb").GetString()).IsEqualTo("#070B12");
            await Assert.That(root.GetProperty("frames").GetInt32()).IsGreaterThanOrEqualTo(30);
            await Assert.That(root.GetProperty("renderMs").GetDouble()).IsGreaterThanOrEqualTo(0);
            await AssertMetricsPass(root);
            JsonElement styles = root.GetProperty("styles");
            await Assert.That(styles.GetArrayLength()).IsEqualTo(3);
            var names = new HashSet<string>();
            foreach (JsonElement style in styles.EnumerateArray())
            {
                names.Add(style.GetProperty("style").GetString() ?? string.Empty);
                await AssertMetricsPass(style);
            }

            await Assert.That(names.SetEquals(new[] { "cel", "balatro", "mix" })).IsTrue();
        }
        finally
        {
            DeleteTempDir(dir);
        }
    }

    [Test]
    public async Task Render_AllBuiltInsAndCustomDemo_PassMetricsThresholds()
    {
        string dir = NewTempDir();
        try
        {
            (string Name, string Id)[] builtIns =
            [
                ("portopus", "portopus"),
                ("seal", "seal"),
                ("beacon-buoy", "beacon-buoy"),
                ("bosun-cat", "bosun-cat"),
                ("hermit-shell", "hermit-shell"),
            ];
            foreach ((string name, string id) in builtIns)
            {
                var run = await RunMascot("render", name, "--states", "all", "--mode", "hybrid", "--style", "balatro", "--out", dir);
                await Assert.That(run.Exit).IsEqualTo(0).Because($"render failed for {name}: {run.Error}");
                string pngPath = Path.Combine(dir, $"{id}-balatro.png");
                string jsonPath = Path.Combine(dir, $"{id}-balatro.json");
                await Assert.That(File.Exists(pngPath)).IsTrue();
                await Assert.That(File.Exists(jsonPath)).IsTrue();
                using JsonDocument document = JsonDocument.Parse(await File.ReadAllTextAsync(jsonPath));
                JsonElement root = document.RootElement;
                await Assert.That(root.GetProperty("pack").GetString()).IsEqualTo(id);
                await Assert.That(root.GetProperty("mode").GetString()).IsEqualTo("hybrid");
                await Assert.That(root.GetProperty("style").GetString()).IsEqualTo("balatro");
                await Assert.That(root.GetProperty("thumbWidth").GetInt32()).IsEqualTo(168);
                await Assert.That(root.GetProperty("thumbHeight").GetInt32()).IsEqualTo(108);
                await Assert.That(root.GetProperty("gridCols").GetInt32()).IsEqualTo(42);
                await Assert.That(root.GetProperty("gridRows").GetInt32()).IsEqualTo(18);
                await AssertMetricsPass(root);
                await Assert.That(root.GetProperty("margins").GetProperty("left").GetDouble()).IsGreaterThan(0.0);
                await Assert.That(root.GetProperty("margins").GetProperty("right").GetDouble()).IsGreaterThan(0.0);
                await Assert.That(root.GetProperty("margins").GetProperty("top").GetDouble()).IsGreaterThanOrEqualTo(8.0);
                await Assert.That(root.GetProperty("margins").GetProperty("bottom").GetDouble()).IsGreaterThan(0.0);
            }

            var custom = await RunMascot("render", Sample("custom-demo.json"), "--states", "all", "--mode", "kitty", "--style", "cel", "--out", dir);
            await Assert.That(custom.Exit).IsEqualTo(0).Because(custom.Error);
            string customJsonPath = Path.Combine(dir, "custom-demo-cel.json");
            await Assert.That(File.Exists(customJsonPath)).IsTrue();
            await Assert.That(File.Exists(Path.Combine(dir, "custom-demo-cel.png"))).IsTrue();
            using JsonDocument customDoc = JsonDocument.Parse(await File.ReadAllTextAsync(customJsonPath));
            JsonElement customRoot = customDoc.RootElement;
            await Assert.That(customRoot.GetProperty("pack").GetString()).IsEqualTo("custom-demo");
            await Assert.That(customRoot.GetProperty("mode").GetString()).IsEqualTo("kitty");
            await AssertMetricsPass(customRoot);
            JsonElement margins = customRoot.GetProperty("margins");
            await Assert.That(margins.GetProperty("left").GetDouble()).IsGreaterThan(15.0);
            await Assert.That(margins.GetProperty("right").GetDouble()).IsGreaterThan(15.0);
            await Assert.That(margins.GetProperty("top").GetDouble()).IsGreaterThan(8.0);
            await Assert.That(margins.GetProperty("bottom").GetDouble()).IsGreaterThan(15.0);

            var alias = await RunMascot("render", "beacon", "--states", "idle", "--mode", "hybrid", "--style", "cel", "--out", dir);
            await Assert.That(alias.Exit).IsEqualTo(0).Because(alias.Error);
            await Assert.That(File.Exists(Path.Combine(dir, "beacon-buoy-cel.png"))).IsTrue();
        }
        finally
        {
            DeleteTempDir(dir);
        }
    }

    [Test]
    public async Task Render_CustomPixelDemo_WritesSheetAndMetrics()
    {
        string dir = NewTempDir();
        try
        {
            var run = await RunMascot("render", Sample("custom-pixel-demo.json"), "--mode", "hybrid", "--style", "mix", "--out", dir);
            await Assert.That(run.Exit).IsEqualTo(0).Because(run.Error);
            await Assert.That(File.Exists(Path.Combine(dir, "custom-pixel-demo-mix.png"))).IsTrue();
            string jsonPath = Path.Combine(dir, "custom-pixel-demo-mix.json");
            await Assert.That(File.Exists(jsonPath)).IsTrue();
            using JsonDocument document = JsonDocument.Parse(await File.ReadAllTextAsync(jsonPath));
            JsonElement root = document.RootElement;
            await Assert.That(root.GetProperty("pack").GetString()).IsEqualTo("custom-pixel-demo");
            await Assert.That(root.GetProperty("style").GetString()).IsEqualTo("mix");
            await Assert.That(root.GetProperty("mode").GetString()).IsEqualTo("hybrid");
            await AssertMetricsPass(root);
        }
        finally
        {
            DeleteTempDir(dir);
        }
    }

    [Test]
    public async Task Render_StyleAllHybrid_WritesThreeSheetsAndOneCombinedJson()
    {
        string dir = NewTempDir();
        try
        {
            string nested = Path.Combine(dir, "nested", "sheets");
            var run = await RunMascot("render", "bosun-cat", "--states", "all", "--mode", "hybrid", "--style", "all", "--out", nested);
            await Assert.That(run.Exit).IsEqualTo(0).Because(run.Error);
            await Assert.That(Directory.Exists(nested)).IsTrue();
            await Assert.That(File.Exists(Path.Combine(nested, "bosun-cat-cel.png"))).IsTrue();
            await Assert.That(File.Exists(Path.Combine(nested, "bosun-cat-balatro.png"))).IsTrue();
            await Assert.That(File.Exists(Path.Combine(nested, "bosun-cat-mix.png"))).IsTrue();
            await Assert.That(File.Exists(Path.Combine(nested, "bosun-cat-all.json"))).IsTrue();
            await Assert.That(File.Exists(Path.Combine(nested, "bosun-cat-cel.json"))).IsFalse();
            using JsonDocument document = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(nested, "bosun-cat-all.json")));
            JsonElement root = document.RootElement;
            await Assert.That(root.GetProperty("mode").GetString()).IsEqualTo("hybrid");
            await Assert.That(root.GetProperty("styles").GetArrayLength()).IsEqualTo(3);
            await AssertMetricsPass(root);
        }
        finally
        {
            DeleteTempDir(dir);
        }
    }

    [Test]
    public async Task Render_DefaultsToSingleBalatroStyle()
    {
        string dir = NewTempDir();
        try
        {
            var run = await RunMascot("render", "portopus", "--states", "idle", "--out", dir);
            await Assert.That(run.Exit).IsEqualTo(0).Because(run.Error);
            await Assert.That(File.Exists(Path.Combine(dir, "portopus-balatro.png"))).IsTrue();
            await Assert.That(File.Exists(Path.Combine(dir, "portopus-balatro.json"))).IsTrue();
            await Assert.That(File.Exists(Path.Combine(dir, "portopus-all.json"))).IsFalse();
            using JsonDocument document = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(dir, "portopus-balatro.json")));
            JsonElement root = document.RootElement;
            await Assert.That(root.GetProperty("style").GetString()).IsEqualTo("balatro");
            await Assert.That(root.GetProperty("mode").GetString()).IsEqualTo("kitty");
            await Assert.That(root.GetProperty("thumbWidth").GetInt32()).IsEqualTo(168);
            await Assert.That(root.GetProperty("thumbHeight").GetInt32()).IsEqualTo(108);
            await AssertMetricsPass(root);
        }
        finally
        {
            DeleteTempDir(dir);
        }
    }

    [Test]
    public async Task Render_RejectsBadArgumentsAndMissingTargets()
    {
        string dir = NewTempDir();
        try
        {
            var noTarget = await RunMascot("render", "--out", dir);
            await Assert.That(noTarget.Exit).IsEqualTo(2);
            await Assert.That(noTarget.Error).Contains("Usage: harbor mascot render");

            var badMode = await RunMascot("render", "portopus", "--mode", "sixel", "--out", dir);
            await Assert.That(badMode.Exit).IsEqualTo(2);
            await Assert.That(badMode.Error).Contains("--mode must be kitty or hybrid");

            var badStyle = await RunMascot("render", "portopus", "--style", "watercolor", "--out", dir);
            await Assert.That(badStyle.Exit).IsEqualTo(2);
            await Assert.That(badStyle.Error).Contains("--style must be");

            var badState = await RunMascot("render", "portopus", "--states", "idle,bogus", "--out", dir);
            await Assert.That(badState.Exit).IsEqualTo(2);
            await Assert.That(badState.Error).Contains("unknown state");

            var missingValue = await RunMascot("render", "portopus", "--out");
            await Assert.That(missingValue.Exit).IsEqualTo(2);

            var unknownOption = await RunMascot("render", "portopus", "--bogus");
            await Assert.That(unknownOption.Exit).IsEqualTo(2);

            var missingFile = await RunMascot("render", Path.Combine(dir, "missing-pack.json"), "--out", dir);
            await Assert.That(missingFile.Exit).IsEqualTo(1);
            await Assert.That(missingFile.Error).Contains("mascot pack not found");

            var unknownName = await RunMascot("render", "not-a-mascot", "--out", dir);
            await Assert.That(unknownName.Exit).IsEqualTo(1);
        }
        finally
        {
            DeleteTempDir(dir);
        }
    }

    [Test]
    public async Task Render_StateSubset_ReportsSelectedFrameCount()
    {
        string dir = NewTempDir();
        try
        {
            var run = await RunMascot("render", "seal", "--states", "idle,cachejackpot", "--mode", "hybrid", "--style", "cel", "--out", dir);
            await Assert.That(run.Exit).IsEqualTo(0).Because(run.Error);
            using JsonDocument document = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(dir, "seal-cel.json")));
            JsonElement root = document.RootElement;
            await Assert.That(root.GetProperty("frames").GetInt32()).IsEqualTo(11);
            await AssertMetricsPass(root);
        }
        finally
        {
            DeleteTempDir(dir);
        }
    }

    private static async Task AssertMetricsPass(JsonElement metrics)
    {
        await Assert.That(metrics.GetProperty("clipped").GetBoolean()).IsFalse();
        await Assert.That(metrics.GetProperty("alphaFringe").GetInt32()).IsEqualTo(0);
        await Assert.That(metrics.GetProperty("backgroundEdgeMatch").GetBoolean()).IsTrue();
        await Assert.That(metrics.GetProperty("backgroundMaxDelta").GetInt32()).IsEqualTo(0);
        await Assert.That(metrics.GetProperty("maxJitterPx").GetDouble()).IsLessThan(6.0);
        await Assert.That(metrics.GetProperty("gridCols").GetInt32()).IsEqualTo(42);
        await Assert.That(metrics.GetProperty("gridRows").GetInt32()).IsEqualTo(18);
        JsonElement bbox = metrics.GetProperty("tightBbox");
        await Assert.That(bbox.GetProperty("width").GetInt32()).IsGreaterThan(0);
        await Assert.That(bbox.GetProperty("height").GetInt32()).IsGreaterThan(0);
        JsonElement margins = metrics.GetProperty("margins");
        await Assert.That(margins.GetProperty("left").GetDouble()).IsGreaterThanOrEqualTo(0.0);
        await Assert.That(margins.GetProperty("top").GetDouble()).IsGreaterThanOrEqualTo(0.0);
        await Assert.That(margins.GetProperty("right").GetDouble()).IsGreaterThanOrEqualTo(0.0);
        await Assert.That(margins.GetProperty("bottom").GetDouble()).IsGreaterThanOrEqualTo(0.0);
        await Assert.That(metrics.GetProperty("renderMs").GetDouble()).IsGreaterThanOrEqualTo(0.0);
    }

    private static string NewTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "harbor-mascot-render-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void DeleteTempDir(string dir)
    {
        if (Directory.Exists(dir))
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
