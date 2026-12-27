using Harbor.App.Cli.Commands;
using Harbor.TestKit;
using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Mascot;
using TUnit.Assertions;
using TUnit.Core;

namespace Harbor.App.Cli.Tests;

/// <summary>
///     WP10d: the mascot render command's extracted owners keep their state and
///     invariants: <see cref="MascotPackResolution" /> owns pack resolution,
///     <see cref="MascotSheetRenderer" /> owns sheet drawing, and
///     <see cref="MascotSheetMetrics" /> owns metric formatting/compositing.
/// </summary>
[NotInParallel]
public sealed class MascotRenderOwnershipTests
{
    [Test]
    public async Task PackResolution_OwnsSdfAndPixelResolution()
    {
        MascotPackResolution builtIn = MascotPackResolution.Resolve("portopus");
        await Assert.That(builtIn.Error).IsNull();
        await Assert.That(builtIn.UseSdf).IsTrue();
        await Assert.That(builtIn.PackId).IsEqualTo("portopus");
        await Assert.That(string.IsNullOrEmpty(builtIn.PackName)).IsFalse();

        MascotPackResolution pixel = MascotPackResolution.Resolve(
            RepoPaths.Combine("samples", "mascots", "custom-pixel-demo.json"));
        await Assert.That(pixel.Error).IsNull();
        await Assert.That(pixel.UseSdf).IsFalse();
        await Assert.That(pixel.BakedPack).IsNotNull();
        await Assert.That(pixel.PackId).IsEqualTo("custom-pixel-demo");

        MascotPackResolution missing = MascotPackResolution.Resolve("not-a-mascot");
        await Assert.That(missing.Error).IsNotNull();
    }

    [Test]
    public async Task SheetRenderer_OwnsGeometryAndMetricsForBothPipelines()
    {
        MascotPackResolution sdfPack = MascotPackResolution.Resolve("portopus");
        MascotSheetRenderer.Render(
            sdfPack,
            MascotArtStyle.HarborCel,
            "hybrid",
            [MascotVisualState.Idle],
            out uint[] sdfSheet,
            out MascotStyleMetrics sdfMetrics);
        await Assert.That(sdfMetrics.Frames).IsEqualTo(10);
        await Assert.That(sdfSheet.Length).IsEqualTo(sdfMetrics.SheetWidth * sdfMetrics.SheetHeight);

        MascotPackResolution pixelPack = MascotPackResolution.Resolve(
            RepoPaths.Combine("samples", "mascots", "custom-pixel-demo.json"));
        MascotSheetRenderer.Render(
            pixelPack,
            MascotArtStyle.HarborMix,
            "kitty",
            [MascotVisualState.Idle],
            out uint[] pixelSheet,
            out MascotStyleMetrics pixelMetrics);
        await Assert.That(pixelMetrics.Frames).IsEqualTo(10);
        await Assert.That(pixelSheet.Length).IsEqualTo(pixelMetrics.SheetWidth * pixelMetrics.SheetHeight);
    }

    [Test]
    public async Task Metrics_OwnsFormattingAndCompositing()
    {
        await Assert.That(MascotSheetMetrics.FormatRgb(0x070B12u)).IsEqualTo("#070B12");
        await Assert.That(MascotSheetRenderer.CompositeOver(0x070B12u, 0xFF11_2233u)).IsEqualTo(0xFF11_2233u);
        await Assert.That(MascotSheetRenderer.CompositeOver(0x070B12u, 0x0000_0000u)).IsEqualTo(0xFF07_0B12u);
    }
}
