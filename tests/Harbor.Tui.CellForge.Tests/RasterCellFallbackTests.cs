using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Raster;
using Harbor.Tui.CellForge.Raster.Drawing;
using Harbor.Tui.CellForge.Raster.Welcome;
using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>SceneCellAdapter half-block and Braille fallback, scene hook and scratch reuse.</summary>
public sealed class RasterCellFallbackTests
{
    private const uint Red = 0xFFFF0000u;
    private const uint Blue = 0xFF0000FFu;

    private sealed class FakeSceneRenderer : IWelcomeSceneRenderer
    {
        public WelcomeSceneFrame LastFrame { get; private set; }

        public IReadOnlyList<WelcomeSceneId> SceneIds { get; } = [WelcomeSceneId.BeaconHeart];

        public IWelcomeScene? GetScene(WelcomeSceneId id) => null;

        public void Render(Canvas canvas, WelcomeSceneId id, WelcomeSceneFrame frame)
        {
            LastFrame = frame;
            Shapes.FillRect(canvas, new EngineCells.Rect(0, 0, canvas.Width, canvas.Height), 0xFF102030u);
        }

        public IReadOnlyList<EngineCells.Rect> GetOverlayExclusions(WelcomeSceneId id) => [];
    }

    [Test]
    public async Task HalfBlock_CarriesTopAndBottomTruecolor()
    {
        var source = new Canvas(8, 8);
        for (int y = 0; y < 4; y++)
        {
            for (int x = 0; x < 8; x++)
            {
                source.SetPixel(x, y, Red);
            }
        }

        for (int y = 4; y < 8; y++)
        {
            for (int x = 0; x < 8; x++)
            {
                source.SetPixel(x, y, Blue);
            }
        }

        var dest = new EngineCells.ScreenBuffer(4, 2);
        var adapter = new SceneCellAdapter();
        adapter.RenderCanvas(source, dest, new EngineCells.Rect(0, 0, 1, 1), CellFallbackOptions.Default);
        EngineCells.Cell cell = dest.Get(0, 0);
        await Assert.That(cell.Rune).IsEqualTo(0x2580);
        await Assert.That(cell.Fg).IsEqualTo(EngineCells.PackedColor.Rgb(255, 0, 0).Value);
        await Assert.That(cell.Bg).IsEqualTo(EngineCells.PackedColor.Rgb(0, 0, 255).Value);
    }

    [Test]
    public async Task Quadrant_CarriesTwoByTwoTruecolorDetail()
    {
        var source = new Canvas(8, 8);
        for (int y = 0; y < 8; y++)
        {
            for (int x = 0; x < 8; x++)
            {
                source.SetPixel(x, y, x < 4 ? Red : Blue);
            }
        }

        var dest = new EngineCells.ScreenBuffer(1, 1);
        var options = new CellFallbackOptions(CellFallbackMode.Quadrant, TrueColor: true, ReducedMotion: false, Intensity: 1f);
        new SceneCellAdapter().RenderCanvas(source, dest, new EngineCells.Rect(0, 0, 1, 1), options);
        EngineCells.Cell cell = dest.Get(0, 0);
        await Assert.That(cell.Rune is 0x258C or 0x2590).IsTrue();
        await Assert.That(EngineCells.PackedColor.FromRaw(cell.Fg).IsRgb).IsTrue();
        await Assert.That(EngineCells.PackedColor.FromRaw(cell.Bg).IsRgb).IsTrue();
    }

    [Test]
    public async Task HalfBlock_TransparentSourceStaysBlank()
    {
        var source = new Canvas(8, 8);
        var dest = new EngineCells.ScreenBuffer(2, 2);
        new SceneCellAdapter().RenderCanvas(source, dest, new EngineCells.Rect(0, 0, 2, 2), CellFallbackOptions.Default);
        await Assert.That(dest.Get(0, 0).Rune).IsEqualTo((int)' ');
        await Assert.That(dest.Get(1, 1).Rune).IsEqualTo((int)' ');
    }

    [Test]
    public async Task Braille_SolidSourceFillsAllDots()
    {
        var source = new Canvas(16, 16);
        source.Clear(0xFFFFFFFFu);
        var dest = new EngineCells.ScreenBuffer(2, 2);
        var options = new CellFallbackOptions(CellFallbackMode.Braille, TrueColor: true, ReducedMotion: false, Intensity: 1f);
        new SceneCellAdapter().RenderCanvas(source, dest, new EngineCells.Rect(0, 0, 1, 1), options);
        await Assert.That(dest.Get(0, 0).Rune).IsEqualTo(0x28FF);
    }

    [Test]
    public async Task RenderScene_UsesFakeRenderer_AndHonorsReducedMotion()
    {
        var fake = new FakeSceneRenderer();
        var dest = new EngineCells.ScreenBuffer(4, 2);
        var adapter = new SceneCellAdapter();
        var options = new CellFallbackOptions(CellFallbackMode.HalfBlock, TrueColor: true, ReducedMotion: true, Intensity: 1f);
        adapter.RenderScene(fake, WelcomeSceneId.BeaconHeart, WelcomeSceneFrame.Default, dest, new EngineCells.Rect(0, 0, 4, 2), options);
        await Assert.That(fake.LastFrame.ReducedMotion).IsTrue();
        await Assert.That(dest.Get(0, 0).Rune).IsEqualTo(0x2580);
        await Assert.That(dest.Get(0, 0).Fg).IsEqualTo(EngineCells.PackedColor.Rgb(0x10, 0x20, 0x30).Value);
    }

    [Test]
    public async Task RenderMascot_PaintsCells_AndReusesScratch()
    {
        var adapter = new SceneCellAdapter();
        var layer = new MascotLayer(64, 64);
        var scene = new MascotHiResScene(MascotCandidateId.Portopus, MascotVisualState.Idle, 0f);
        var dest = new EngineCells.ScreenBuffer(10, 8);
        adapter.RenderMascot(layer, scene, dest, new EngineCells.Rect(0, 0, 10, 8), CellFallbackOptions.Default);
        uint[] scratch = adapter.ScratchForTests.BackingForTests;
        adapter.RenderMascot(layer, scene, dest, new EngineCells.Rect(0, 0, 10, 8), CellFallbackOptions.Default);
        await Assert.That(ReferenceEquals(scratch, adapter.ScratchForTests.BackingForTests)).IsTrue();

        bool anyPainted = false;
        for (int y = 0; y < dest.Rows; y++)
        {
            for (int x = 0; x < dest.Cols; x++)
            {
                anyPainted |= dest.Get(x, y).Rune != (int)' ';
            }
        }

        await Assert.That(anyPainted).IsTrue();
    }

    [Test]
    public async Task HalfBlock_AreaFilterBlendsMixedBlock()
    {
        var source = new Canvas(8, 8);
        for (int y = 0; y < 4; y++)
        {
            for (int x = 0; x < 8; x++)
            {
                source.SetPixel(x, y, x < 4 ? Red : Blue);
            }
        }

        for (int y = 4; y < 8; y++)
        {
            for (int x = 0; x < 8; x++)
            {
                source.SetPixel(x, y, Red);
            }
        }

        var dest = new EngineCells.ScreenBuffer(1, 1);
        new SceneCellAdapter().RenderCanvas(source, dest, new EngineCells.Rect(0, 0, 1, 1), CellFallbackOptions.Default);
        EngineCells.Cell cell = dest.Get(0, 0);
        uint fg = cell.Fg;
        byte r = (byte)(fg >> 16);
        byte g = (byte)(fg >> 8);
        byte b = (byte)fg;
        await Assert.That(r > 100 && b > 100).IsTrue();
        await Assert.That(g < 40).IsTrue();
    }

    [Test]
    public async Task HalfBlock_PreservesBrightDetailInsideDarkBlock()
    {
        var source = new Canvas(8, 8);
        source.Clear(0xFF101820u);
        for (int y = 1; y <= 2; y++)
        {
            for (int x = 3; x <= 4; x++)
            {
                source.SetPixel(x, y, 0xFFF2E4C8u);
            }
        }

        var dest = new EngineCells.ScreenBuffer(1, 1);
        new SceneCellAdapter().RenderCanvas(source, dest, new EngineCells.Rect(0, 0, 1, 1), CellFallbackOptions.Default);
        uint fg = dest.Get(0, 0).Fg;
        int luma = (((int)(byte)(fg >> 16) * 299) + ((int)(byte)(fg >> 8) * 587) + ((int)(byte)fg * 114)) / 1000;
        await Assert.That(luma).IsGreaterThan(150);
    }

    [Test]
    public async Task HalfBlock_PreservesDarkDetailInsideLightBlock()
    {
        var source = new Canvas(8, 8);
        source.Clear(0xFFF2E4C8u);
        for (int y = 1; y <= 2; y++)
        {
            for (int x = 3; x <= 4; x++)
            {
                source.SetPixel(x, y, 0xFF101820u);
            }
        }

        var dest = new EngineCells.ScreenBuffer(1, 1);
        new SceneCellAdapter().RenderCanvas(source, dest, new EngineCells.Rect(0, 0, 1, 1), CellFallbackOptions.Default);
        uint fg = dest.Get(0, 0).Fg;
        int luma = (((int)(byte)(fg >> 16) * 299) + ((int)(byte)(fg >> 8) * 587) + ((int)(byte)fg * 114)) / 1000;
        await Assert.That(luma).IsLessThan(160);
    }

    [Test]
    public async Task HalfBlock_StrongEdgeDoesNotCreatePaleFringe()
    {
        // Dark silhouette outline plus a bright rim clipped to the block border:
        // detail weighting used to turn this mixed 4x4 block into a pale grey cell.
        var source = new Canvas(4, 8);
        for (int y = 0; y < 8; y++)
        {
            for (int x = 0; x < 4; x++)
            {
                bool rim = y < 4 && x == 3;
                source.SetPixel(x, y, rim ? 0xFFF0EEE4u : 0xFF0A141Eu);
            }
        }

        var dest = new EngineCells.ScreenBuffer(1, 1);
        new SceneCellAdapter().RenderCanvas(source, dest, new EngineCells.Rect(0, 0, 1, 1), CellFallbackOptions.Default);
        uint fg = dest.Get(0, 0).Fg;
        int luma = (((int)(byte)(fg >> 16) * 299) + ((int)(byte)(fg >> 8) * 587) + ((int)(byte)fg * 114)) / 1000;
        await Assert.That(luma).IsLessThan(80);
    }

    [Test]
    public async Task HalfBlock_StrongEdgeFollowsDominantSide()
    {
        var brightMajority = new Canvas(4, 8);
        for (int y = 0; y < 8; y++)
        {
            for (int x = 0; x < 4; x++)
            {
                bool dark = y < 4 && x == 0;
                brightMajority.SetPixel(x, y, dark ? 0xFF0A141Eu : 0xFFC8CDD2u);
            }
        }

        var dest = new EngineCells.ScreenBuffer(1, 1);
        new SceneCellAdapter().RenderCanvas(brightMajority, dest, new EngineCells.Rect(0, 0, 1, 1), CellFallbackOptions.Default);
        uint fg = dest.Get(0, 0).Fg;
        int luma = (((int)(byte)(fg >> 16) * 299) + ((int)(byte)(fg >> 8) * 587) + ((int)(byte)fg * 114)) / 1000;
        await Assert.That(luma).IsGreaterThan(150);
    }

    [Test]
    public async Task HalfBlock_StrongEdgeTiePrefersDarkOutline()
    {
        var source = new Canvas(4, 8);
        for (int y = 0; y < 8; y++)
        {
            for (int x = 0; x < 4; x++)
            {
                bool rim = y < 4 && x >= 2;
                source.SetPixel(x, y, rim ? 0xFFDADDD8u : 0xFF0A141Eu);
            }
        }

        var dest = new EngineCells.ScreenBuffer(1, 1);
        new SceneCellAdapter().RenderCanvas(source, dest, new EngineCells.Rect(0, 0, 1, 1), CellFallbackOptions.Default);
        uint fg = dest.Get(0, 0).Fg;
        int luma = (((int)(byte)(fg >> 16) * 299) + ((int)(byte)(fg >> 8) * 587) + ((int)(byte)fg * 114)) / 1000;
        await Assert.That(luma).IsLessThan(80);
    }

    [Test]
    public async Task NonTrueColor_Uses256GrayRampWithDithering()
    {
        var source = new Canvas(32, 16);
        source.Clear(0xFF808080u);
        var dest = new EngineCells.ScreenBuffer(4, 1);
        var options = new CellFallbackOptions(CellFallbackMode.HalfBlock, TrueColor: false, ReducedMotion: false, Intensity: 1f);
        new SceneCellAdapter().RenderCanvas(source, dest, new EngineCells.Rect(0, 0, 4, 1), options);
        var levels = new HashSet<byte>();
        for (int x = 0; x < 4; x++)
        {
            byte index = EngineCells.PackedColor.FromRaw(dest.Get(x, 0).Fg).Index;
            await Assert.That(index >= 232).IsTrue();
            await Assert.That(index <= 255).IsTrue();
            levels.Add(index);
        }

        await Assert.That(levels.Count > 1).IsTrue();
    }

    [Test]
    public async Task Braille_DithersMidtoneInsteadOfHardThreshold()
    {
        var source = new Canvas(16, 16);
        source.Clear(0xFF808080u);
        var dest = new EngineCells.ScreenBuffer(2, 2);
        var options = new CellFallbackOptions(CellFallbackMode.Braille, TrueColor: true, ReducedMotion: false, Intensity: 1f);
        new SceneCellAdapter().RenderCanvas(source, dest, new EngineCells.Rect(0, 0, 1, 1), options);
        int rune = dest.Get(0, 0).Rune;
        await Assert.That(rune >= 0x2801).IsTrue();
        await Assert.That(rune < 0x28FF).IsTrue();
    }
}
