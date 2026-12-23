using System.Threading.Tasks;
using Harbor.TestKit;
using Harbor.Tui.CellForge.Effects;
using TUnit.Assertions;
using TUnit.Core;
using Engine = Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>Steady-state allocation gates for effect timers and effect batches.</summary>
[NotInParallel]
public sealed class EffectsPerfGateTests
{
    private sealed class PersistentEffect : Effect
    {
        public PersistentEffect()
            : base(new Engine.Rect(0, 0, 8, 4))
        {
        }

        public override bool Done => false;

        public override void Process(float deltaMs, Engine.ScreenBuffer buffer, Engine.Rect area)
        {
            _ = buffer.At(area.X, area.Y);
        }
    }

    [Test]
    [Timeout(300_000)]
    public async Task Timer_And_Batch_SteadyState_Allocate_Zero_Bytes_Per_Frame()
    {
        var timer = new EffectTimer(100f, Ease.QuadOut);
        var batch = new EffectBatch(capacity: 4);
        batch.Add(new PersistentEffect());
        var buffer = new Engine.ScreenBuffer(8, 4);
        var area = new Engine.Rect(0, 0, 8, 4);

        for (int i = 0; i < 25; i++)
        {
            timer.Process(16f);
            if (timer.Done)
            {
                timer.Reset();
            }

            batch.Process(16f, buffer, area);
        }

        PerfGateResult result = await PerfGate.MeasureAsync(
            work: frames => Task.FromResult(Measure(frames, timer, batch, buffer, area)),
            units: 80,
            options: new PerfGateOptions
            {
                Label = "effects-timer-batch",
                MaxBytesPerUnit = 0,
                RequirePositiveBytes = false,
                MaxProbeUnitsPerUnit = double.PositiveInfinity,
                WarmupRounds = 1,
                Rounds = 5,
            });

        await result.AssertWithinBudgetsAsync("effects timer and batch per frame");
    }

    [Test]
    [Timeout(300_000)]
    public async Task Glitch_And_Snapshot_SteadyState_Allocate_Zero_Bytes_Per_Frame()
    {
        var buffer = new Engine.ScreenBuffer(8, 4);
        var area = new Engine.Rect(0, 0, 8, 4);
        uint fg = Engine.PackedColor.Rgb(200, 100, 50).Value;
        Engine.Cell cell = Engine.Cell.FromRaw('A', fg, 0u, 0, Engine.Cell.Narrow);
        buffer.Fill(area, in cell);
        var glitch = new GlitchEffect(100f, 1f, seed: 7);
        var crossfade = new SnapshotCrossfade(100f);
        crossfade.Capture(buffer, area);

        for (int i = 0; i < 25; i++)
        {
            StepGlitchAndSnapshot(glitch, crossfade, buffer, area);
        }

        PerfGateResult result = await PerfGate.MeasureAsync(
            work: frames => Task.FromResult(MeasureGlitchSnapshot(frames, glitch, crossfade, buffer, area)),
            units: 80,
            options: new PerfGateOptions
            {
                Label = "effects-glitch-snapshot",
                MaxBytesPerUnit = 0,
                RequirePositiveBytes = false,
                MaxProbeUnitsPerUnit = double.PositiveInfinity,
                WarmupRounds = 1,
                Rounds = 5,
            });

        await result.AssertWithinBudgetsAsync("glitch and snapshot crossfade per frame");
    }

    private static void StepGlitchAndSnapshot(
        GlitchEffect glitch, SnapshotCrossfade crossfade, Engine.ScreenBuffer buffer, Engine.Rect area)
    {
        glitch.Process(16f, buffer, area);
        if (glitch.Done)
        {
            glitch.Reset();
        }

        crossfade.Capture(buffer, area);
        crossfade.Process(16f, buffer, area);
        if (crossfade.Done)
        {
            crossfade.Reset();
        }
    }

    private static PerfGateLeg Measure(
        int frames,
        EffectTimer timer,
        EffectBatch batch,
        Engine.ScreenBuffer buffer,
        Engine.Rect area) =>
        AllocationProbe.MeasureThreadLeg(() =>
        {
            for (int i = 0; i < frames; i++)
            {
                timer.Process(16f);
                if (timer.Done)
                {
                    timer.Reset();
                }

                batch.Process(16f, buffer, area);
            }
        });

    private static PerfGateLeg MeasureGlitchSnapshot(
        int frames,
        GlitchEffect glitch,
        SnapshotCrossfade crossfade,
        Engine.ScreenBuffer buffer,
        Engine.Rect area) =>
        AllocationProbe.MeasureThreadLeg(() =>
        {
            for (int i = 0; i < frames; i++)
            {
                StepGlitchAndSnapshot(glitch, crossfade, buffer, area);
            }
        });
}
