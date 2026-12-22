using System;
using System.Threading.Tasks;
using Harbor.TestKit;
using Harbor.Tui.CellForge.Brand;
using TUnit.Assertions;
using TUnit.Core;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>
/// Hard allocation gates for the brand mascot engine: SDF render/tick (default
/// Portopus scene with overlays and hybrid glyph conversion) and the baked
/// frame player must allocate zero bytes per frame in steady state.
/// Time travel is reported through PerfGate but the byte budget is the hard
/// machine-independent verdict.
/// </summary>
[NotInParallel]
public sealed class BrandEnginePerfGateTests
{
    [Test]
    [Timeout(300_000)]
    public async Task SdfTick_SteadyState_AllocatesZeroBytesPerFrame()
    {
        var engine = new MascotEngine(MascotCandidateId.Portopus, 28, 9, MascotColorMode.TrueColor);
        engine.State = MascotVisualState.Approval;
        engine.SetActiveSubagents(2);
        engine.SetActiveTools(2);

        long now = 0;
        for (int i = 0; i < 25; i++)
        {
            _ = engine.Tick(now, true);
            now += MascotEngine.TickIntervalMs;
        }

        long[] clock = [now];
        PerfGateResult result = await PerfGate.MeasureAsync(
            work: frames => Task.FromResult(MeasureTicks(engine, frames, clock)),
            units: 80,
            options: new PerfGateOptions
            {
                Label = "brand-sdf-tick",
                MaxBytesPerUnit = 0,
                RequirePositiveBytes = false,
                MaxProbeUnitsPerUnit = double.PositiveInfinity,
                WarmupRounds = 1,
                Rounds = 5,
            });

        await result.AssertWithinBudgetsAsync("brand mascot SDF render/tick per frame");
    }

    [Test]
    [Timeout(300_000)]
    public async Task SdfTick_AllArtStyles_SteadyState_AllocatesZeroBytesPerFrame()
    {
        MascotEngine[] engines =
        [
            CreateSteadyEngine(MascotArtStyle.HarborCel),
            CreateSteadyEngine(MascotArtStyle.BalatroArcade),
            CreateSteadyEngine(MascotArtStyle.HarborMix),
        ];
        long now = 0;
        for (int i = 0; i < 25; i++)
        {
            for (int e = 0; e < engines.Length; e++)
            {
                _ = engines[e].Tick(now, true);
            }

            now += MascotEngine.TickIntervalMs;
        }

        long[] clock = [now];
        PerfGateResult result = await PerfGate.MeasureAsync(
            work: frames => Task.FromResult(MeasureStyles(engines, frames, clock)),
            units: 40,
            options: new PerfGateOptions
            {
                Label = "brand-sdf-tick-all-styles",
                MaxBytesPerUnit = 0,
                RequirePositiveBytes = false,
                MaxProbeUnitsPerUnit = double.PositiveInfinity,
                WarmupRounds = 1,
                Rounds = 5,
            });

        await result.AssertWithinBudgetsAsync("brand mascot SDF render/tick per frame across styles");
    }

    [Test]
    [Timeout(300_000)]
    public async Task BakedFramePlayer_SteadyState_AllocatesZeroBytesPerFrame()
    {
        BakedFrameTable table = BuildTable();
        var player = new BakedFramePlayer();
        player.Register(MascotVisualState.Idle, table);
        var destination = new MascotCell[table.CellsPerFrame];
        long[] clock = [0];
        _ = player.Advance(0, MascotVisualState.Idle);
        _ = player.CopyCurrentFrame(destination);

        PerfGateResult result = await PerfGate.MeasureAsync(
            work: frames => Task.FromResult(MeasurePlayer(player, frames, destination, clock)),
            units: 500,
            options: new PerfGateOptions
            {
                Label = "brand-baked-player",
                MaxBytesPerUnit = 0,
                RequirePositiveBytes = false,
                MaxProbeUnitsPerUnit = double.PositiveInfinity,
                WarmupRounds = 1,
                Rounds = 5,
            });

        await result.AssertWithinBudgetsAsync("brand baked frame player per frame");
    }

    private static PerfGateLeg MeasureTicks(MascotEngine engine, int frames, long[] clock) =>
        AllocationProbe.MeasureThreadLeg(() =>
        {
            long now = clock[0];
            for (int i = 0; i < frames; i++)
            {
                _ = engine.Tick(now, true);
                now += MascotEngine.TickIntervalMs;
            }

            clock[0] = now;
        });

    private static MascotEngine CreateSteadyEngine(MascotArtStyle style)
    {
        var engine = new MascotEngine(MascotCandidateId.Portopus, 28, 9, MascotColorMode.TrueColor, false, style);
        engine.State = MascotVisualState.CacheJackpot;
        engine.SetCacheHitRatio(0.92f);
        engine.SetActiveSubagents(2);
        return engine;
    }

    private static PerfGateLeg MeasureStyles(MascotEngine[] engines, int frames, long[] clock) =>
        AllocationProbe.MeasureThreadLeg(() =>
        {
            long now = clock[0];
            for (int i = 0; i < frames; i++)
            {
                for (int e = 0; e < engines.Length; e++)
                {
                    _ = engines[e].Tick(now, true);
                }

                now += MascotEngine.TickIntervalMs;
            }

            clock[0] = now;
        });

    private static PerfGateLeg MeasurePlayer(
        BakedFramePlayer player,
        int frames,
        MascotCell[] destination,
        long[] clock) =>
        AllocationProbe.MeasureThreadLeg(() =>
        {
            long now = clock[0];
            for (int i = 0; i < frames; i++)
            {
                now += 100;
                _ = player.Advance(now, MascotVisualState.Idle);
                _ = player.CopyCurrentFrame(destination);
            }

            clock[0] = now;
        });

    private static BakedFrameTable BuildTable()
    {
        const int cols = 4;
        const int rows = 4;
        const int frames = 4;
        var cells = new MascotCell[cols * rows * frames];
        int index = 0;
        for (int frame = 0; frame < frames; frame++)
        {
            for (int row = 0; row < rows; row++)
            {
                for (int col = 0; col < cols; col++)
                {
                    int rune = 'A' + ((frame + col + row) % 8);
                    cells[index++] = new MascotCell(rune, MascotColor.Rgb((byte)(frame * 40), 120, 200));
                }
            }
        }

        return BakedFrameTable.Create(cols, rows, 10, BakedGlyphStyle.Ascii, cells);
    }
}
