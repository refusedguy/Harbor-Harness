namespace Harbor.Tui.PerfTests;

using Harbor.Ui.App.Streaming;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Harbor.TestKit;
using Harbor.Tui.CellForge;
using Harbor.Tui.CellForge.Input;
using Harbor.Tui.CellForge.Parsing;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Streaming;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Rendering;
using Harbor.Ui.Framework.Rendering.Widgets;
using Rect = Harbor.Ui.Framework.Rendering.Rect;
using ScreenBuffer = Harbor.Ui.Framework.Rendering.ScreenBuffer;
using EngineCells = Harbor.Tui.CellForge.Rendering;

/// <summary>
///     Report-only interactive TUI metrics: frame distribution, input-to-frame
///     latency, damage ratio, per-scenario allocations, GC observations and
///     parser throughput. No wall-clock or allocation thresholds live here;
///     deterministic counts and positive controls keep a dead instrument from
///     passing as a zero measurement.
/// </summary>
internal static class InteractiveMetricsSuite
{
    internal const int Cols = 120;
    internal const int Rows = 500;
    internal const int FrameWarmup = 200;
    internal const int FrameSamples = 500;
    internal const int GlowWarmup = 200;
    internal const int GlowSamples = 300;

    internal static LatencySummary RunFrameDistribution(bool hinted, bool glow, int warmup, int samples)
    {
        using var probe = new InteractiveProbe(interactiveChrome: false, deterministic: false);
        probe.Populate();

        GlowEffect? effect = null;
        EngineCells.Rect glowRect = default;
        EngineCells.PackedColor accent = default;
        if (glow)
        {
            Rect statusRect = probe.Screen.Status.Rect;
            glowRect = new EngineCells.Rect(0, Math.Max(0, statusRect.Y), Cols, Math.Max(1, statusRect.Height));
            accent = EngineCells.PackedColor.FromRaw(ChatPalette.Warning.Value);
            effect = new GlowEffect();
            probe.Session.Effects.Set(0, effect);
        }

        for (int i = 0; i < warmup; i++)
        {
            if (effect is not null)
            {
                effect.Update(new GlowRegion(glowRect, accent, 0.5 + (0.5 * Math.Sin(i / 10.0))));
            }

            probe.RenderSteadyFrame(hinted, syncOverlays: false);
        }

        var samplesTicks = new List<long>(samples);
        for (int i = 0; i < samples; i++)
        {
            if (effect is not null)
            {
                effect.Update(new GlowRegion(glowRect, accent, 0.5 + (0.5 * Math.Sin(i / 10.0))));
            }

            long start = Stopwatch.GetTimestamp();
            probe.RenderSteadyFrame(hinted, syncOverlays: false);
            samplesTicks.Add(Stopwatch.GetTimestamp() - start);
        }

        LatencySummary summary = LatencySummary.FromTicks(samplesTicks);
        Emit(
            $"frame-budget profile={(glow ? "armed-glow" : hinted ? "hinted" : "full-scan")} " +
            $"surface={Cols}x{Rows} warmup={warmup} samples={samples} " +
            $"min_ms={Format(summary.MinMs)} p50_ms={Format(summary.P50Ms)} p95_ms={Format(summary.P95Ms)} " +
            $"p99_ms={Format(summary.P99Ms)} max_ms={Format(summary.MaxMs)}");
        return summary;
    }

    internal static LatencySummary RunInputLatency()
    {
        const int warmupKeys = 32;
        const int measuredKeys = 200;

        using var probe = new InteractiveProbe(interactiveChrome: true, deterministic: true);
        probe.Populate();
        probe.Composer.RestoreToComposer("hello");

        byte[][] cycle =
        [
            "\u001B[D"u8.ToArray(),
            "\u001B[C"u8.ToArray(),
            "x"u8.ToArray(),
            "\u007F"u8.ToArray(),
        ];

        for (int i = 0; i < warmupKeys; i++)
        {
            FeedKeyAndFrame(probe, cycle[i % cycle.Length], hinted: false);
        }

        probe.Backend.Reset();
        long stateChanges = 0;
        var ticks = new List<long>(measuredKeys);
        for (int i = 0; i < measuredKeys; i++)
        {
            byte[] bytes = cycle[i % cycle.Length];
            int lengthBefore = probe.Composer.Buffer.Length;
            int cursorBefore = probe.Composer.Buffer.Cursor;
            long revisionBefore = probe.Composer.Revision;

            long start = Stopwatch.GetTimestamp();
            FeedKeyAndFrame(probe, bytes, hinted: false);
            ticks.Add(Stopwatch.GetTimestamp() - start);

            if (lengthBefore != probe.Composer.Buffer.Length
                || cursorBefore != probe.Composer.Buffer.Cursor
                || revisionBefore != probe.Composer.Revision)
            {
                stateChanges++;
            }
        }

        if (stateChanges != measuredKeys)
        {
            throw new InvalidOperationException(
                $"input latency script expected {measuredKeys} observable edits, observed {stateChanges}");
        }

        if (probe.Backend.Writes != measuredKeys)
        {
            throw new InvalidOperationException(
                $"input latency script expected {measuredKeys} frames, shipped {probe.Backend.Writes}");
        }

        LatencySummary summary = LatencySummary.FromTicks(ticks);
        Emit(
            $"input-latency parser=eof-path keys={measuredKeys} warmup={warmupKeys} pacer=off " +
            $"state_changes={stateChanges} frames={probe.Backend.Writes} " +
            $"min_ms={Format(summary.MinMs)} p50_ms={Format(summary.P50Ms)} p95_ms={Format(summary.P95Ms)} " +
            $"p99_ms={Format(summary.P99Ms)} max_ms={Format(summary.MaxMs)}");
        return summary;
    }

    private static void FeedKeyAndFrame(InteractiveProbe probe, byte[] bytes, bool hinted)
    {
        probe.Parser.Parse(bytes);
        while (probe.Parser.TryTakeEvent(out InputEvent evt))
        {
            if (evt.Kind == InputEventKind.Key)
            {
                _ = probe.Composer.HandleKey(evt.Key);
            }
        }

        probe.RenderSteadyFrame(hinted, syncOverlays: false);
    }

    internal static DamageSummary RunDamageScenarios()
    {
        using var probe = new InteractiveProbe(interactiveChrome: false, deterministic: false);
        probe.Populate();
        for (int i = 0; i < FrameWarmup; i++)
        {
            probe.RenderSteadyFrame(hinted: true, syncOverlays: false);
        }

        probe.CopyPaintTo(probe.Snapshot);
        probe.Backend.Reset();
        EngineCells.EngineStageCounters.Reset();
        EngineCells.EngineStageCounters.Enabled = true;
        FrameDamageSummary hintedFrame;
        EngineCells.EngineStageSnapshot hintedCounters;
        try
        {
            hintedFrame = probe.RenderSteadyFrame(hinted: true, syncOverlays: false);
            hintedCounters = EngineCells.EngineStageCounters.Snapshot();
        }
        finally
        {
            EngineCells.EngineStageCounters.Enabled = false;
            EngineCells.EngineStageCounters.Reset();
        }

        long hintedChanged = probe.CountChangedSinceSnapshot();
        long totalCells = (long)probe.Session.CurrentCols * probe.Session.CurrentRows;
        long hintedBytes = probe.Backend.Bytes;
        Emit(
            $"damage scenario=steady-hinted total_cells={totalCells} changed_cells={hintedChanged} " +
            $"changed_ratio={Format((double)hintedChanged / totalCells)} hint_area={hintedFrame.HintArea} " +
            $"hint_hits={hintedCounters.HintHits} hint_misses={hintedCounters.HintMisses} terminal_writes={hintedCounters.TerminalWrites} " +
            $"emitted_bytes={hintedBytes}");

        using var inputProbe = new InteractiveProbe(interactiveChrome: true, deterministic: true);
        inputProbe.Populate();
        inputProbe.Composer.RestoreToComposer("hello");
        for (int i = 0; i < 32; i++)
        {
            FeedKeyAndFrame(inputProbe, "\u001B[D"u8.ToArray(), hinted: false);
            FeedKeyAndFrame(inputProbe, "\u001B[C"u8.ToArray(), hinted: false);
        }

        inputProbe.CopyPaintTo(inputProbe.Snapshot);
        inputProbe.Backend.Reset();
        EngineCells.EngineStageCounters.Reset();
        EngineCells.EngineStageCounters.Enabled = true;
        FrameDamageSummary inputFrame;
        EngineCells.EngineStageSnapshot inputCounters;
        try
        {
            FeedKeyAndFrame(inputProbe, "x"u8.ToArray(), hinted: false);
            inputFrame = inputProbe.LastFrameDamage;
            inputCounters = EngineCells.EngineStageCounters.Snapshot();
        }
        finally
        {
            EngineCells.EngineStageCounters.Enabled = false;
            EngineCells.EngineStageCounters.Reset();
        }

        long inputChanged = inputProbe.CountChangedSinceSnapshot();
        long inputTotal = (long)inputProbe.Session.CurrentCols * inputProbe.Session.CurrentRows;
        Emit(
            $"damage scenario=input-full-scan total_cells={inputTotal} changed_cells={inputChanged} " +
            $"changed_ratio={Format((double)inputChanged / inputTotal)} hint_area={inputFrame.HintArea} " +
            $"hint_hits={inputCounters.HintHits} hint_misses={inputCounters.HintMisses} terminal_writes={inputCounters.TerminalWrites} " +
            $"emitted_bytes={inputProbe.Backend.Bytes}");

        if (hintedChanged <= 0)
        {
            throw new InvalidOperationException("steady hinted frame changed zero cells; positive control failed");
        }

        if (hintedCounters.HintHits <= 0 || hintedCounters.HintMisses != 0)
        {
            throw new InvalidOperationException(
                $"steady hinted frame expected hint hits > 0 and misses 0, got hits={hintedCounters.HintHits} misses={hintedCounters.HintMisses}");
        }

        if (inputChanged <= 0)
        {
            throw new InvalidOperationException("input frame changed zero cells; positive control failed");
        }

        return new DamageSummary(
            hintedChanged,
            totalCells,
            hintedCounters.HintHits,
            hintedCounters.HintMisses,
            inputChanged,
            inputTotal);
    }

    internal static AllocationSummary RunAllocationScenarios()
    {
        var rows = new List<AllocationRow>();

        // Steady hinted frame, same 120x500 timeline + status hint as RendererMoatPerfTests.
        using (var probe = new InteractiveProbe(interactiveChrome: false, deterministic: false))
        {
            probe.Populate();
            for (int i = 0; i < 500; i++)
            {
                probe.RenderSteadyFrame(hinted: true, syncOverlays: false);
            }

            rows.Add(MeasureThread(
                "steady-hinted-frame",
                ops: 1000,
                probe.RenderSteadyFrameBound(hinted: true)));
        }

        // Streaming token push + measure + paint through the live markdown block.
        {
            var block = new StreamingMarkdownBlock();
            var buffer = new ScreenBuffer(100, 30);
            var ctx = new BlockPaintContext(buffer, new Rect(0, 0, 100, 30), tick: 0);
            const string chunk = "token ";
            for (int i = 0; i < 200; i++)
            {
                block.Push(chunk);
                _ = block.Measure(100);
                block.Paint(ctx);
            }

            rows.Add(MeasureThread(
                "stream-token-push-render",
                ops: 500,
                () =>
                {
                    block.Push(chunk);
                    _ = block.Measure(100);
                    block.Paint(ctx);
                }));
            GC.KeepAlive(block);
        }

        // Tool-call result card completion and paint.
        {
            var info = new ToolCallInfo("perf-tool", "edit", "{\"path\":\"src/perf.cs\"}");
            var body = new ToolResultBody(
                string.Join("\n", Enumerable.Range(0, 8).Select(i => $"changed line {i}")),
                isError: false,
                TimeSpan.FromMilliseconds(12));
            var buffer = new ScreenBuffer(100, 30);
            var ctx = new BlockPaintContext(buffer, new Rect(0, 0, 100, 30), tick: 0);
            for (int i = 0; i < 100; i++)
            {
                var block = new ToolCallBlock(info);
                block.State.Complete(body);
                _ = block.Measure(100);
                block.Paint(ctx);
            }

            rows.Add(MeasureThread(
                "tool-card-complete-render",
                ops: 500,
                () =>
                {
                    var block = new ToolCallBlock(info);
                    block.State.Complete(body);
                    _ = block.Measure(100);
                    block.Paint(ctx);
                }));
            GC.KeepAlive(body);
        }

        // Wheel scroll + full-scan frame on the populated interactive screen.
        using (var probe = new InteractiveProbe(interactiveChrome: true, deterministic: true))
        {
            probe.Populate();
            for (int i = 0; i < 100; i++)
            {
                probe.Screen.Timeline.Timeline.ScrollUp(3);
                probe.RenderSteadyFrame(hinted: false, syncOverlays: false);
            }

            int toggle = 0;
            rows.Add(MeasureThread(
                "wheel-scroll-frame",
                ops: 200,
                () =>
                {
                    if ((toggle++ & 1) == 0)
                    {
                        probe.Screen.Timeline.Timeline.ScrollUp(3);
                    }
                    else
                    {
                        probe.Screen.Timeline.Timeline.ScrollDown(3);
                    }

                    probe.RenderSteadyFrame(hinted: false, syncOverlays: false);
                }));
        }

        // Bracketed paste parse + composer apply.
        {
            var parser = new EscapeSequenceParser();
            var composer = new ComposerController();
            byte[] paste = Encoding.UTF8.GetBytes(
                "\u001B[200~pasted text line 1\npasted text line 2 with 12345\u001B[201~");
            for (int i = 0; i < 100; i++)
            {
                parser.Parse(paste);
                while (parser.TryTakeEvent(out InputEvent evt))
                {
                    if (evt.Kind == InputEventKind.Paste)
                    {
                        composer.RestoreToComposer(evt.Paste.Text);
                    }
                }

                composer.Buffer.Clear();
            }

            rows.Add(MeasureThread(
                "paste-parse-apply",
                ops: 500,
                () =>
                {
                    parser.Parse(paste);
                    while (parser.TryTakeEvent(out InputEvent evt))
                    {
                        if (evt.Kind == InputEventKind.Paste)
                        {
                            composer.RestoreToComposer(evt.Paste.Text);
                        }
                    }

                    composer.Buffer.Clear();
                }));
        }

        // Resize toggle plus full-scan frame.
        using (var probe = new InteractiveProbe(interactiveChrome: true, deterministic: true))
        {
            probe.Populate();
            for (int i = 0; i < 50; i++)
            {
                probe.Session.Resize(100, 40);
                probe.RenderSteadyFrame(hinted: false, syncOverlays: false);
                probe.Session.Resize(Cols, Rows);
                probe.RenderSteadyFrame(hinted: false, syncOverlays: false);
            }

            int toggle = 0;
            rows.Add(MeasureThread(
                "resize-frame",
                ops: 100,
                () =>
                {
                    if ((toggle++ & 1) == 0)
                    {
                        probe.Session.Resize(100, 40);
                    }
                    else
                    {
                        probe.Session.Resize(Cols, Rows);
                    }

                    probe.RenderSteadyFrame(hinted: false, syncOverlays: false);
                }));
        }

        // Dialog overlay open + frame, then dismiss + frame.
        using (var probe = new InteractiveProbe(interactiveChrome: true, deterministic: true))
        {
            probe.Populate();
            for (int i = 0; i < 50; i++)
            {
                probe.Screen.Dialog.ShowAlert("Perf", "Overlay open/close scenario");
                probe.RenderSteadyFrame(hinted: false, syncOverlays: true);
                probe.Screen.Dialog.Dismiss();
                probe.RenderSteadyFrame(hinted: false, syncOverlays: true);
            }

            rows.Add(MeasureThread(
                "overlay-open-close-pair",
                ops: 100,
                () =>
                {
                    probe.Screen.Dialog.ShowAlert("Perf", "Overlay open/close scenario");
                    probe.RenderSteadyFrame(hinted: false, syncOverlays: true);
                    probe.Screen.Dialog.Dismiss();
                    probe.RenderSteadyFrame(hinted: false, syncOverlays: true);
                }));
        }

        foreach (AllocationRow row in rows)
        {
            Emit(
                $"allocation scenario={row.Name} ops={row.Ops} total_bytes={row.TotalBytes} " +
                $"bytes_per_op={Format(row.BytesPerOp)}");
        }

        return new AllocationSummary(rows);
    }

    private static AllocationRow MeasureThread(string name, int ops, Action step)
    {
        long total = AllocationProbe.MeasureThread(() =>
        {
            for (int i = 0; i < ops; i++)
            {
                step();
            }
        });
        return new AllocationRow(name, ops, total, (double)total / ops);
    }

    internal static GcSummary RunGcObservation()
    {
        const int frames = 500;
        using var probe = new InteractiveProbe(interactiveChrome: true, deterministic: true);
        probe.Populate();
        var parser = new EscapeSequenceParser();
        byte[] paste = Encoding.UTF8.GetBytes("\u001B[200~gc observation paste payload 1234567890\u001B[201~");
        for (int i = 0; i < 20; i++)
        {
            probe.RenderSteadyFrame(hinted: false, syncOverlays: false);
        }

        int gen0Before = GC.CollectionCount(0);
        int gen1Before = GC.CollectionCount(1);
        int gen2Before = GC.CollectionCount(2);
        TimeSpan pauseBefore = GC.GetTotalPauseDuration();
        long allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);

        for (int i = 0; i < frames; i++)
        {
            if (i % 2 == 0)
            {
                parser.Parse(paste);
                while (parser.TryTakeEvent(out InputEvent evt))
                {
                    if (evt.Kind == InputEventKind.Paste)
                    {
                        probe.Composer.RestoreToComposer(evt.Paste.Text);
                    }
                }
            }

            if (i % 4 == 0)
            {
                probe.Screen.Timeline.Timeline.Append(
                    new AssistantMarkdownBlock($"## Stream {i}\nText with **bold** and `code` spans.\n- a\n- b\n"));
            }

            probe.RenderSteadyFrame(hinted: (i % 2) == 1, syncOverlays: false);
        }

        int gen0 = GC.CollectionCount(0) - gen0Before;
        int gen1 = GC.CollectionCount(1) - gen1Before;
        int gen2 = GC.CollectionCount(2) - gen2Before;
        TimeSpan pause = GC.GetTotalPauseDuration() - pauseBefore;
        long allocated = GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore;

        Emit(
            $"gc workload=mixed-input-stream frames={frames} gen0={gen0} gen1={gen1} gen2={gen2} " +
            $"pause_ms={Format(pause.TotalMilliseconds)} allocated_bytes={allocated} " +
            $"bytes_per_frame={Format((double)allocated / frames)}");
        return new GcSummary(frames, gen0, gen1, gen2, pause, allocated);
    }

    internal static ParserSummary RunParserThroughput()
    {
        byte[] stream = BuildParserStream();
        const int chunkA = 7;
        const int chunkB = 37;
        const int warmupRounds = 2;
        const int measuredRounds = 5;

        long countA = CountParserEvents(stream, chunkA, out int malformedA, out int ignoredA);
        long countB = CountParserEvents(stream, chunkB, out int malformedB, out int ignoredB);
        if (countA <= 0 || countA != countB)
        {
            throw new InvalidOperationException(
                $"parser fixture event count mismatch across chunking: {countA} vs {countB}");
        }

        if (malformedA != 0 || malformedB != 0)
        {
            throw new InvalidOperationException(
                $"parser fixture must be well-formed; malformed={malformedA}/{malformedB}");
        }

        long repeats = Math.Max(1, 262_144 / stream.Length);
        long bytesPerRound = (long)stream.Length * repeats;
        var rates = new List<double>(measuredRounds);
        long eventsPerRound = countB * repeats;

        for (int round = 0; round < warmupRounds + measuredRounds; round++)
        {
            var parser = new EscapeSequenceParser();
            long start = Stopwatch.GetTimestamp();
            long events = 0;
            for (long r = 0; r < repeats; r++)
            {
                events += ParseAndDrain(parser, stream, chunkB);
            }

            long elapsed = Stopwatch.GetTimestamp() - start;
            if (events != eventsPerRound)
            {
                throw new InvalidOperationException(
                    $"parser round event count drifted: expected {eventsPerRound}, got {events}");
            }

            if (round >= warmupRounds)
            {
                double seconds = (double)elapsed / Stopwatch.Frequency;
                rates.Add(bytesPerRound / seconds);
            }
        }

        rates.Sort();
        double median = rates[rates.Count / 2];
        Emit(
            $"parser bytes_per_round={bytesPerRound} events_per_round={eventsPerRound} chunks={chunkB} " +
            $"ignored={ignoredB} malformed={malformedB} rounds={measuredRounds} " +
            $"median_bytes_per_sec={Format(median)} median_mib_per_sec={Format(median / (1024.0 * 1024.0))}");
        Emit(
            $"runtime os={RuntimeInformation.OSDescription.Replace(' ', '_')} arch={RuntimeInformation.ProcessArchitecture} " +
            $"framework={RuntimeInformation.FrameworkDescription.Replace(' ', '_')}");
        return new ParserSummary(stream.Length, eventsPerRound, median, malformedB, ignoredB);
    }

    private static long CountParserEvents(byte[] stream, int chunkSize, out int malformed, out int ignored)
    {
        var parser = new EscapeSequenceParser();
        long count = ParseAndDrain(parser, stream, chunkSize);
        malformed = parser.MalformedSequenceCount;
        ignored = parser.IgnoredSequenceCount;
        return count;
    }

    private static long ParseAndDrain(EscapeSequenceParser parser, byte[] stream, int chunkSize)
    {
        long events = 0;
        for (int offset = 0; offset < stream.Length; offset += chunkSize)
        {
            parser.Parse(stream.AsSpan(offset, Math.Min(chunkSize, stream.Length - offset)));
            while (parser.TryTakeEvent(out _))
            {
                events++;
            }
        }

        return events;
    }

    private static byte[] BuildParserStream()
    {
        var sb = new StringBuilder();
        sb.Append("The quick brown fox jumps over the lazy dog. ");
        sb.Append("Привет мир 😀 ");
        sb.Append("\u001B[A\u001B[B\u001B[C\u001B[D");
        sb.Append("\u001B[1;5A\u001B[13;2u\u001B[97;5u");
        sb.Append("\u001B[<0;10;5M\u001B[<0;10;5m\u001B[<65;4;4M");
        sb.Append("\u001B[I\u001B[O");
        sb.Append("\u001B[?1u\u001B[?2004;2$y\u001B[10;20R\u001B[?62;1;6c");
        sb.Append("\u001B]11;rgb:0a0a/0e0e/1414\u001B\\");
        sb.Append("\u001B[200~pasted text with words and numbers 12345\u001B[201~");
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    internal static void Emit(string line)
    {
        Console.Out.WriteLine("[interactive-perf] " + line);
        string? path = Environment.GetEnvironmentVariable("HARBOR_TUI_INTERACTIVE_REPORT");
        if (!string.IsNullOrEmpty(path))
        {
            File.AppendAllText(path, "[interactive-perf] " + line + Environment.NewLine);
        }
    }

    internal static string Format(double value) => value.ToString("F3", CultureInfo.InvariantCulture);
}

internal readonly record struct LatencySummary(
    int Count,
    double MinMs,
    double P50Ms,
    double P95Ms,
    double P99Ms,
    double MaxMs)
{
    internal static LatencySummary FromTicks(List<long> ticks)
    {
        if (ticks.Count == 0)
        {
            throw new ArgumentException("latency sample set is empty", nameof(ticks));
        }

        ticks.Sort();
        double Ms(int index) => ticks[index] * 1000.0 / Stopwatch.Frequency;
        return new LatencySummary(
            ticks.Count,
            Ms(0),
            Ms(PercentileIndex(ticks.Count, 0.50)),
            Ms(PercentileIndex(ticks.Count, 0.95)),
            Ms(PercentileIndex(ticks.Count, 0.99)),
            Ms(ticks.Count - 1));
    }

    private static int PercentileIndex(int count, double percentile) =>
        Math.Clamp((int)Math.Ceiling(percentile * count) - 1, 0, count - 1);
}

internal readonly record struct FrameDamageSummary(bool Broad, int FxCount, long HintArea);

internal readonly record struct DamageSummary(
    long HintedChanged,
    long HintedTotal,
    long HintedHits,
    long HintedMisses,
    long InputChanged,
    long InputTotal);

internal readonly record struct AllocationRow(string Name, int Ops, long TotalBytes, double BytesPerOp);

internal readonly record struct AllocationSummary(IReadOnlyList<AllocationRow> Rows);

internal readonly record struct GcSummary(
    int Frames,
    int Gen0,
    int Gen1,
    int Gen2,
    TimeSpan Pause,
    long AllocatedBytes);

internal readonly record struct ParserSummary(
    int StreamBytes,
    long EventsPerRound,
    double MedianBytesPerSec,
    int Malformed,
    int Ignored);

internal sealed class InteractiveProbe : IDisposable
{
    public InteractiveProbe(bool interactiveChrome, bool deterministic)
    {
        Backend = new CountingBackend();
        var writer = new AnsiWriter(Backend, syncUpdates: true);
        Session = new ScreenSession(writer, InteractiveMetricsSuite.Cols, InteractiveMetricsSuite.Rows);
        Composer = new ComposerController();
        Status = new StatusViewModel
        {
            Model = "kilocode/tencent/hy3:free",
            Mode = StatusBarMode.Running,
        };

        Screen = deterministic
            ? ChatScreen.Build(Composer, Status, enableEntranceFx: false, fixedTick: 0)
            : ChatScreen.Build(Composer, Status);

        if (interactiveChrome)
        {
            Screen.Composer.ShowChrome = true;
            Screen.Composer.ShowFeedback = true;
            Screen.Status.ShowChrome = true;
            Screen.Timeline.Timeline.ShowSeparators = true;
            Screen.Timeline.Timeline.ShowScrollbar = true;
            Screen.Timeline.Timeline.BudgetBytes = Math.Max(Screen.Timeline.Timeline.BudgetBytes, 16L << 20);
        }

        Snapshot = new ScreenBuffer(InteractiveMetricsSuite.Cols, InteractiveMetricsSuite.Rows);
    }

    public const int Cols = InteractiveMetricsSuite.Cols;
    public const int Rows = InteractiveMetricsSuite.Rows;

    public CountingBackend Backend { get; }
    public ScreenSession Session { get; }
    public ChatScreen Screen { get; }
    public ComposerController Composer { get; }
    public StatusViewModel Status { get; }
    public EscapeSequenceParser Parser { get; } = new();
    public ScreenBuffer Snapshot { get; }
    public Rect[] FxScratch { get; } = new Rect[VirtualizedChatTimeline.MaxFxDamage];
    public FrameDamageSummary LastFrameDamage { get; private set; }

    public void Populate()
    {
        var timeline = Screen.Timeline.Timeline;
        for (int i = 0; timeline.TotalHeight < Rows * 2 && i < 2000; i++)
        {
            timeline.Append(new UserBlock($"user prompt {i} asking something reasonably long to wrap around the width"));
            timeline.Append(new AssistantMarkdownBlock(
                $"## Answer {i}\nText with **bold** spans and `code` spans.\n- point a\n- point b\n- point c\n"));
            var tool = new ToolCallBlock(new ToolCallInfo(
                $"t{i}", "edit", $"{{\"path\":\"src/f{i}.cs\",\"lines\":[1,2]}}"));
            tool.State.Complete(new ToolResultBody("ok", isError: false, TimeSpan.FromMilliseconds(5)));
            timeline.Append(tool);
            _ = timeline.PrepareFrame(Cols, Rows);
        }

        if (timeline.Count == 0)
        {
            throw new InvalidOperationException("interactive probe populated an empty timeline");
        }
    }

    public FrameDamageSummary RenderSteadyFrame(bool hinted, bool syncOverlays)
    {
        int cols = Session.CurrentCols;
        int rows = Session.CurrentRows;
        Screen.Tree.Solve(cols, rows);
        Rect tlRect = Screen.Timeline.Rect;
        _ = Screen.Timeline.Timeline.PrepareFrame(tlRect.Width, Math.Max(0, tlRect.Height));

        Session.BeginFrame();
        if (syncOverlays)
        {
            Screen.SyncOverlays(new Rect(0, 0, cols, rows));
        }

        Screen.Tree.PaintAll(Session.PaintBuffer);

        bool broad = Screen.Timeline.Timeline.ConsumeFrameDamage(FxScratch, out int fxCount);
        bool hintedFrame = false;
        if (hinted)
        {
            if (!broad)
            {
                Rect statusRect = Screen.Status.Rect;
                if (statusRect.Height > 0)
                {
                    Session.Damage(new Rect(0, statusRect.Y, cols, statusRect.Height));
                }

                for (int i = 0; i < fxCount; i++)
                {
                    Session.Damage(FxScratch[i]);
                }

                hintedFrame = true;
            }
        }

        long hintArea = Session.Engine.HintArea();
        Session.FlushFrame();
        LastFrameDamage = new FrameDamageSummary(broad || !hintedFrame, fxCount, hintArea);
        return LastFrameDamage;
    }

    public Action RenderSteadyFrameBound(bool hinted) => () => RenderSteadyFrame(hinted, syncOverlays: false);

    public void CopyPaintTo(ScreenBuffer target)
    {
        int cols = Session.PaintBuffer.Cols;
        int rows = Session.PaintBuffer.Rows;
        if (target.Cols != cols || target.Rows != rows)
        {
            target.Resize(cols, rows);
        }

        for (int y = 0; y < rows; y++)
        {
            for (int x = 0; x < cols; x++)
            {
                target.At(x, y) = Session.PaintBuffer.Get(x, y);
            }
        }
    }

    public long CountChangedSinceSnapshot()
    {
        int cols = Session.PaintBuffer.Cols;
        int rows = Session.PaintBuffer.Rows;
        if (Snapshot.Cols != cols || Snapshot.Rows != rows)
        {
            return -1;
        }

        long changed = 0;
        for (int y = 0; y < rows; y++)
        {
            for (int x = 0; x < cols; x++)
            {
                if (Snapshot.Get(x, y) != Session.PaintBuffer.Get(x, y))
                {
                    changed++;
                }
            }
        }

        return changed;
    }

    public void Dispose()
    {
    }
}
