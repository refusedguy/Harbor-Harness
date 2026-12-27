using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Input;
using Harbor.Tui.CellForge.Mascot;
using Harbor.Tui.CellForge.UiDebug;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Rendering;
using Harbor.Ui.Framework.Rendering.Input;
using Harbor.Ui.Framework.Services;
using TUnit.Assertions;
using TUnit.Core;
using Harbor.Ui.App.Settings;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>
///     Focused ownership tests for the extracted headless UI debug owners:
///     step parser, runtime clock, capture helpers, copy tracker and session
///     composition of the copy state owner.
/// </summary>
public sealed class UiDebugOwnershipTests
{
    [Test]
    public async Task StepParser_NormalizesAndParsesScenarioValues()
    {
        await Assert.That(UiDebugStepParser.Normalize("Model-Picker_X")).IsEqualTo("modelpickerx");
        await Assert.That(UiDebugStepParser.ParseMascot("3d")).IsEqualTo(MascotMode.Panel);
        await Assert.That(UiDebugStepParser.ParseQuips("ru-memes")).IsEqualTo(MascotQuipMode.RuMemes);
        await Assert.That(UiDebugStepParser.TryParseMascotState("cache-jackpot", out MascotVisualState state)).IsTrue();
        await Assert.That(state).IsEqualTo(MascotVisualState.CacheJackpot);
        await Assert.That(UiDebugStepParser.ParseMouseType("wheel-up")).IsEqualTo(MouseEventType.WheelUp);
        await Assert.That(UiDebugStepParser.ParseMouseButton("right")).IsEqualTo(MouseButton.Right);
        await Assert.That(UiDebugStepParser.ParseToastKind("warning")).IsEqualTo(ToastKind.Warning);
        await Assert.That(UiDebugStepParser.NormalizeStatusName("error")).IsEqualTo("error");
        await Assert.That(UiDebugStepParser.IsNamedCanvasPack(MascotPack.ForCandidateName("bosun"))).IsTrue();

        await Assert.That(UiDebugStepParser.TryParseKey("ctrl+shift+tab", out KeyEvent key, out string? error)).IsTrue();
        await Assert.That(error).IsNull();
        await Assert.That(key.Key).IsEqualTo(KeyCode.Tab);
        await Assert.That(key.Modifiers).IsEqualTo(KeyModifiers.Ctrl | KeyModifiers.Shift);

        await Assert.That(UiDebugStepParser.TryParseKey("space", out KeyEvent space, out _)).IsTrue();
        await Assert.That(space.Character.ToString()).IsEqualTo(" ");

        await Assert.That(UiDebugStepParser.TryParseKey("not-a-key", out _, out string? bad)).IsFalse();
        await Assert.That(bad).Contains("unknown key");
    }

    [Test]
    public async Task Clock_AdvanceMovesLogicalAndProviderTime_ProviderOnlyKeepsLogicalTime()
    {
        var clock = new UiDebugClock();
        clock.SetInitial(100);
        clock.Advance(16);
        clock.AdvanceProviderOnly(500);

        await Assert.That(clock.NowMs).IsEqualTo(116L);
        await Assert.That(clock.Now).IsEqualTo(DateTimeOffset.UnixEpoch.AddMilliseconds(116));
        await Assert.That(clock.GetTimestamp()).IsEqualTo(616L);
        await Assert.That(clock.GetUtcNow()).IsEqualTo(DateTimeOffset.UnixEpoch.AddMilliseconds(616));
    }

    [Test]
    public async Task CaptureHelpers_MatchScreenTextAndParseCompactTokens()
    {
        var buffer = new ScreenBuffer(12, 3);
        buffer.SetText(0, 0, "hello world", CellStyle.Plain);
        buffer.SetText(1, 1, "copy", CellStyle.Plain);
        buffer.SetText(8, 1, "×", CellStyle.Plain);

        await Assert.That(UiDebugCaptureHelpers.TryFindText(buffer, new Rect(0, 0, 12, 3), "world", out Rect text)).IsTrue();
        await Assert.That(text).IsEqualTo(new Rect(6, 0, 5, 1));
        await Assert.That(UiDebugCaptureHelpers.TryFindGlyph(buffer, new Rect(0, 0, 12, 3), '×', '✕', out Rect glyph)).IsTrue();
        await Assert.That(glyph).IsEqualTo(new Rect(8, 1, 1, 1));
        await Assert.That(UiDebugCaptureHelpers.TryFindText(buffer, new Rect(0, 0, 12, 3), "missing", out _)).IsFalse();
        await Assert.That(UiDebugCaptureHelpers.TryFindGlyph(buffer, new Rect(0, 0, 12, 3), 'q', '\0', out _)).IsFalse();

        await Assert.That(UiDebugCaptureHelpers.ReadRow(buffer, 0, 12, 0)).IsEqualTo("hello world");
        await Assert.That(UiDebugCaptureHelpers.ReadRow(buffer, 0, 12, 1)).IsEqualTo(" copy   ×");
        await Assert.That(UiDebugCaptureHelpers.ReadText(buffer, new Rect(0, 0, 5, 2))).IsEqualTo("hello\n copy");
        await Assert.That(UiDebugCaptureHelpers.ReadRow(buffer, 0, 12, -1)).IsEqualTo(string.Empty);
        await Assert.That(UiDebugCaptureHelpers.ToDebugRect(new Rect(1, 2, 3, 4)))
            .IsEqualTo(new UiDebugRect(1, 2, 3, 4));

        await Assert.That(UiDebugCaptureHelpers.ParseCompactTokens("12.5K")).IsEqualTo(12500L);
        await Assert.That(UiDebugCaptureHelpers.ParseCompactTokens("2M")).IsEqualTo(2_000_000L);
        await Assert.That(UiDebugCaptureHelpers.ParseCompactTokens("  ")).IsNull();
        await Assert.That(UiDebugCaptureHelpers.ParseCompactTokens("abc")).IsNull();
    }

    [Test]
    public async Task CopyTracker_OwnsHitsClipboardAndFrameClear()
    {
        var toasts = new ToastOverlay();
        var copy = new UiDebugCopyTracker(toasts);
        copy.RegisterHit(2, new Rect(1, 1, 4, 1));
        copy.RegisterHit(5, new Rect(6, 1, 2, 1));

        await Assert.That(copy.TryHitAt(3, 1, out int block)).IsTrue();
        await Assert.That(block).IsEqualTo(2);
        await Assert.That(copy.TryHitAt(7, 1, out int second)).IsTrue();
        await Assert.That(second).IsEqualTo(5);
        await Assert.That(copy.TryHitAt(0, 0, out _)).IsFalse();

        copy.CopyText("abc", "scenario");
        UiDebugClipboard first = copy.Capture();
        await Assert.That(first.Text).IsEqualTo("abc");
        await Assert.That(first.Source).IsEqualTo("scenario");
        await Assert.That(first.Count).IsEqualTo(1);
        await Assert.That(toasts.Count).IsEqualTo(1);

        copy.ClearFrameHits();
        await Assert.That(copy.TryHitAt(3, 1, out _)).IsFalse();
        UiDebugClipboard afterClear = copy.Capture();
        await Assert.That(afterClear.Text).IsEqualTo("abc");
        await Assert.That(afterClear.Count).IsEqualTo(1);

        copy.CopyText("abcd", "scenario");
        await Assert.That(copy.Capture().Count).IsEqualTo(2);
        await Assert.That(toasts.Count).IsEqualTo(2);
    }

    [Test]
    public async Task Session_CopyStateFlowsThroughCopyTrackerOwner()
    {
        var scenario = new UiDebugScenario(
            Cols: 100,
            Rows: 30,
            IncludeSidebar: false,
            Steps:
            [
                new UiDebugStep("copy", Text: "hello"),
                new UiDebugStep("frame"),
                new UiDebugStep("copy"),
                new UiDebugStep("frame"),
            ]);
        using var session = new UiDebugSession(scenario);
        var result = session.Run();
        await Assert.That(result.IsSuccess).IsTrue();
        IReadOnlyList<UiDebugSnapshot> frames = result.Value;

        await Assert.That(frames[0].Clipboard.Text).IsEqualTo("hello");
        await Assert.That(frames[0].Clipboard.Source).IsEqualTo("scenario");
        await Assert.That(frames[0].Clipboard.Count).IsEqualTo(1);
        await Assert.That(frames[1].Clipboard.Text).IsEqualTo("hello");
        await Assert.That(frames[1].Clipboard.Count).IsEqualTo(1);
    }
}
