using Harbor.Tui.CellForge.Effects;
using Engine = Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Tests;

public sealed class EffectsCompositionTests
{
    private sealed class StepEffect : Effect
    {
        public readonly float Duration;
        public float Remaining;
        public int Processes;
        public int Resets;
        public float LastAlpha;
        public bool LastReversed;

        public StepEffect(float durationMs = 100f)
            : base(new Engine.Rect(0, 0, 4, 2))
        {
            Duration = durationMs;
            Remaining = durationMs;
        }

        public override bool Done => Remaining <= 0f;

        public override void Process(float deltaMs, Engine.ScreenBuffer buffer, Engine.Rect area)
        {
            Processes++;
            LastAlpha = Alpha;
            LastReversed = Reversed;
            Remaining -= deltaMs;
        }

        public override void Reset()
        {
            Resets++;
            Remaining = Duration;
        }
    }

    private static Engine.ScreenBuffer Buffer() => new(4, 2);

    [Test]
    public async Task Batch_Tracks_Effects_And_Removes_Done_In_Order()
    {
        var batch = new EffectBatch(capacity: 3);
        var first = new StepEffect(50f);
        var second = new StepEffect(100f);
        EffectKey k1 = batch.Add(first);
        EffectKey k2 = batch.AddUnique(new EffectKey(42), second);
        await Assert.That(k1.IsValid).IsTrue();
        await Assert.That(batch.AddUnique(new EffectKey(42), new StepEffect())).IsEqualTo(k2);
        await Assert.That(batch.ActiveCount).IsEqualTo(2);
        await Assert.That(batch.IsRunning).IsTrue();
        await Assert.That(batch.Cancel(new EffectKey(999))).IsFalse();

        Engine.ScreenBuffer buffer = Buffer();
        batch.Process(50f, buffer, new Engine.Rect(0, 0, 4, 2));
        await Assert.That(first.Done).IsTrue();
        await Assert.That(second.Done).IsFalse();
        await Assert.That(batch.ActiveCount).IsEqualTo(1);

        var third = new StepEffect(25f);
        EffectKey k3 = batch.Add(third);
        await Assert.That(k3.IsValid).IsTrue();
        await Assert.That(batch.Remove(k2)).IsTrue();
        await Assert.That(batch.ActiveCount).IsEqualTo(1);
        batch.Process(25f, buffer);
        await Assert.That(batch.ActiveCount).IsEqualTo(0);
        await Assert.That(batch.IsRunning).IsFalse();

        batch.Add(new StepEffect());
        batch.Clear();
        await Assert.That(batch.ActiveCount).IsEqualTo(0);
    }

    [Test]
    public async Task Sequence_Advances_One_Child_Per_Completion()
    {
        var a = new StepEffect(50f);
        var b = new StepEffect(50f);
        var seq = new SequenceEffect(a, b);
        Engine.ScreenBuffer buffer = Buffer();
        seq.Process(50f, buffer, new Engine.Rect(0, 0, 4, 2));
        await Assert.That(a.Processes).IsEqualTo(1);
        await Assert.That(b.Processes).IsEqualTo(0);
        await Assert.That(seq.CurrentIndex).IsEqualTo(1);
        await Assert.That(seq.Done).IsFalse();
        seq.Process(50f, buffer, new Engine.Rect(0, 0, 4, 2));
        await Assert.That(b.Processes).IsEqualTo(1);
        await Assert.That(seq.Done).IsTrue();
    }

    [Test]
    public async Task Parallel_Processes_Children_Until_All_Done()
    {
        var a = new StepEffect(50f);
        var b = new StepEffect(100f);
        var par = new ParallelEffect(a, b);
        Engine.ScreenBuffer buffer = Buffer();
        par.Process(50f, buffer, new Engine.Rect(0, 0, 4, 2));
        await Assert.That(par.ActiveCount).IsEqualTo(1);
        await Assert.That(b.Processes).IsEqualTo(1);
        await Assert.That(par.Done).IsFalse();
        par.Process(50f, buffer, new Engine.Rect(0, 0, 4, 2));
        await Assert.That(par.Done).IsTrue();
    }

    [Test]
    public async Task Delay_Withholds_Child_And_Forwards_Leftover_Time()
    {
        var inner = new StepEffect(100f);
        var delay = new DelayEffect(50f, inner);
        Engine.ScreenBuffer buffer = Buffer();
        delay.Process(30f, buffer, new Engine.Rect(0, 0, 4, 2));
        await Assert.That(inner.Processes).IsEqualTo(0);
        await Assert.That(delay.RemainingDelayMs).IsEqualTo(20f);
        delay.Process(30f, buffer, new Engine.Rect(0, 0, 4, 2));
        await Assert.That(inner.Processes).IsEqualTo(1);
        await Assert.That(inner.Remaining).IsEqualTo(90f);
        await Assert.That(delay.Done).IsFalse();
        delay.Process(100f, buffer, new Engine.Rect(0, 0, 4, 2));
        await Assert.That(delay.Done).IsTrue();
    }

    [Test]
    public async Task Repeat_PingPong_Freeze_And_Remap_Compose()
    {
        Engine.ScreenBuffer buffer = Buffer();
        var rect = new Engine.Rect(0, 0, 4, 2);

        var repeated = new StepEffect(50f);
        var repeat = new RepeatEffect(repeated, 2);
        repeat.Process(50f, buffer, rect);
        await Assert.That(repeat.Done).IsFalse();
        await Assert.That(repeated.Resets).IsEqualTo(1);
        repeat.Process(50f, buffer, rect);
        await Assert.That(repeat.Done).IsTrue();

        var pingInner = new StepEffect(50f);
        var ping = new PingPongEffect(pingInner);
        ping.Process(50f, buffer, rect);
        await Assert.That(ping.IsReversePass).IsTrue();
        await Assert.That(pingInner.Reversed).IsTrue();
        ping.Process(50f, buffer, rect);
        await Assert.That(ping.Done).IsTrue();

        var frozenInner = new StepEffect(100f);
        var freeze = new FreezeAtEffect(frozenInner, 50f);
        freeze.Process(20f, buffer, rect);
        freeze.Process(40f, buffer, rect);
        await Assert.That(freeze.IsFrozen).IsTrue();
        await Assert.That(freeze.Done).IsTrue();
        await Assert.That(frozenInner.Remaining).IsEqualTo(50f);

        var alphaInner = new AlphaEffect();
        var remap = new RemapAlphaEffect(alphaInner, Ease.QuadOut, 0.2f, 1f);
        remap.Process(16f, buffer, rect);
        await Assert.That(MathF.Abs(alphaInner.Alpha - 0.8f)).IsLessThan(0.0001f);

        var timerInner = new AlphaEffect();
        var timed = new RemapAlphaEffect(timerInner, new EffectTimer(100f), 0.2f, 1f);
        timed.Process(50f, buffer, rect);
        await Assert.That(MathF.Abs(timerInner.LastAlpha - 0.4f)).IsLessThan(0.0001f);
    }

    private sealed class AlphaEffect : Effect
    {
        public float LastAlpha;

        public AlphaEffect()
            : base(new Engine.Rect(0, 0, 4, 2))
        {
        }

        public override bool Done => false;

        public override void Process(float deltaMs, Engine.ScreenBuffer buffer, Engine.Rect area)
        {
            LastAlpha = Alpha;
            Alpha = 0.5f;
        }
    }
}
