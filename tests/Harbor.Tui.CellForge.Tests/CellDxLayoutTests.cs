using System.Collections.Immutable;
using CSharpFunctionalExtensions;
using System.Text;
using Harbor.DesignSystem;
using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Layout;
using Harbor.Tui.CellForge.Mascot;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge;
using Harbor.Tui.CellForge.Welcome;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.Overlays;
using Harbor.Ui.App.Auth;
using Harbor.Ui.Framework.Services;
using Harbor.Ui.App.Projection;
using Harbor.Ui.App.Settings;
using Harbor.Ui.App.SessionPicker;
using Harbor.Ui.App.Shell;
using Harbor.Ui.App.State;
using Harbor.Ui.App.Welcome;
using Harbor.Ui.Framework.Rendering;
using Harbor.Ui.Framework.Rendering.Input;
using Harbor.Ui.Framework.Rendering.Widgets;
using TUnit.Core;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>
/// CellForge DX layer: CellLayout/CellCard geometry, hit regions, key bindings
/// and layout caching over the shared ScreenBuffer primitives.
/// </summary>
public class CellDxLayoutTests
{
    private enum SampleAction : byte
    {
        None = 0,
        Pick,
        Other,
    }

    private readonly record struct SampleProps(int Count, string Text);

    private sealed class TestSettingsStore : IClientPreferencesStore
    {
        public UiSettings Value { get; private set; } = UiSettings.Default;

        public Result<UiSettings> Load() => Result.Success(Value);

        public Result Save(UiSettings settings)
        {
            Value = settings;
            return Result.Success();
        }
    }

    private sealed class SampleComponent : CellComponent<SampleProps, SampleAction>
    {
        public override CellLayout<SampleAction> Build(in SampleProps props, int width)
        {
            var card = new CellCard<SampleAction>(width);
            card.Text(props.Text, ChatPalette.Dim);
            card.ButtonRow(
                [new CellButton<SampleAction>("p", "pick", SampleAction.Pick)],
                ChatPalette.Dim);
            for (int i = 0; i < props.Count; i++)
            {
                card.Text("row" + i, ChatPalette.Dim);
            }

            return card.Build();
        }
    }

    private sealed class RoleResolver(int role, CellStyle style) : ICellStyleResolver
    {
        public CellStyle Resolve(int styleRole, in CellStyle baseStyle) =>
            styleRole == role ? style : baseStyle;
    }

    [Test]
    public async Task CellCard_WrapsText_TruncatesAndCommitsRowsAndShapes()
    {
        var card = new CellCard<SampleAction>(12);
        card.Text("hello world", ChatPalette.Dim);          // truncated to 12: "hello world"
        card.Wrapped("alpha beta gamma", 6, ChatPalette.ToolArgs, x: 2);
        card.Input("reason: ", "abc", new CellStyle(ChatPalette.Warning));
        card.Separator(ChatPalette.Dim);
        card.Rail(new Rune('|'), ChatPalette.Dim, height: 2, x: 11);

        CellLayout<SampleAction> layout = card.Build();

        await Assert.That(card.Width).IsEqualTo(12);
        await Assert.That(layout.Width).IsEqualTo(12);
        await Assert.That(layout.Height).IsEqualTo(1 + 3 + 1 + 1);
        await Assert.That(layout.Spans[0].Text).IsEqualTo("hello world");
        await Assert.That(layout.Spans[0].X).IsEqualTo(0);
        await Assert.That(layout.Spans[1].X).IsEqualTo(2);
        await Assert.That(layout.Spans[1].Text).IsEqualTo("alpha");
        await Assert.That(layout.Spans[2].Text).IsEqualTo("beta");
        await Assert.That(layout.Spans[3].Text).IsEqualTo("gamma");

        bool sawInput = false;
        for (int i = 0; i < layout.Spans.Count; i++)
        {
            if (layout.Spans[i].Text == "reason: abc_")
            {
                sawInput = true;
            }
        }

        await Assert.That(sawInput).IsTrue();
        await Assert.That(layout.Rails.Count).IsEqualTo(2);
        await Assert.That(layout.Rails[0].Width).IsEqualTo(12);
        await Assert.That(layout.Rails[0].Height).IsEqualTo(1);
        await Assert.That(layout.Rails[1].X).IsEqualTo(11);
        await Assert.That(layout.Rails[1].Height).IsEqualTo(2);
    }

    [Test]
    public async Task CellCard_TextAt_PlacesMultiColumnRowsAtExplicitY()
    {
        var card = new CellCard<SampleAction>(20);
        card.TextAt("left", ChatPalette.Dim, 0, 2, truncate: false);
        card.TextAt("right", ChatPalette.ToolArgs, 10, 2, truncate: false);
        card.TextAt("footer", ChatPalette.Dim, 0, 0, truncate: false);

        CellLayout<SampleAction> layout = card.Build();

        await Assert.That(layout.Height).IsEqualTo(3);
        await Assert.That(layout.Spans[0].Y).IsEqualTo(2);
        await Assert.That(layout.Spans[1].Y).IsEqualTo(2);
        await Assert.That(layout.Spans[1].X).IsEqualTo(10);
        await Assert.That(layout.Spans[2].Y).IsEqualTo(0);
    }

    [Test]
    public async Task WhichKeyHelpOverlay_RepaintReusesLayout_UntilContextChanges()
    {
        var overlay = new WhichKeyHelpOverlay();
        overlay.Show();
        var buffer = TestRender.Buffer(80, 24);
        var viewport = new Rect(0, 0, 80, 24);

        overlay.Paint(buffer, viewport);
        overlay.Paint(buffer, viewport);
        await Assert.That(overlay.LayoutBuildsForTests).IsEqualTo(1);
        await Assert.That(overlay.MeasureBuildsForTests).IsEqualTo(1);

        _ = overlay.ComputeBox(viewport);
        await Assert.That(overlay.MeasureBuildsForTests).IsEqualTo(1);

        overlay.Show(new WhichKeyContext("timeline", null));
        overlay.Paint(buffer, viewport);
        await Assert.That(overlay.LayoutBuildsForTests).IsEqualTo(2);
        await Assert.That(overlay.MeasureBuildsForTests).IsEqualTo(2);
        overlay.Paint(buffer, viewport);
        await Assert.That(overlay.LayoutBuildsForTests).IsEqualTo(2);
    }

    [Test]
    public async Task WhichKeyHelpComponent_RoutesShiftedQuestionAndRefusesCommandChord()
    {
        await Assert.That(WhichKeyHelpComponent.TryRoute(
            KeyEvent.Char(new Rune('?'), KeyModifiers.Shift),
            out WhichKeyAction shifted)).IsTrue();
        await Assert.That(shifted).IsEqualTo(WhichKeyAction.Dismiss);
        await Assert.That(WhichKeyHelpComponent.TryRoute(
            KeyEvent.Char(new Rune('?'), KeyModifiers.Ctrl),
            out _)).IsFalse();
        await Assert.That(WhichKeyHelpComponent.TryRoute(
            KeyEvent.Simple(KeyCode.Escape),
            out WhichKeyAction escape)).IsTrue();
        await Assert.That(escape).IsEqualTo(WhichKeyAction.Dismiss);
    }

    [Test]
    public async Task FilePickerView_RepaintReusesLayout_UntilSelectionOrWidthChanges()
    {
        var picker = new FilePickerView();
        picker.Show([
            new FilePickerItem("src/a.cs", "1 line", PreviewLines: ["class A"]),
            new FilePickerItem("README.md", "docs"),
        ]);
        var buffer = TestRender.Buffer(70, 10);
        var rect = new Rect(2, 1, 66, 8);

        picker.Paint(buffer, rect);
        picker.Paint(buffer, rect);
        await Assert.That(picker.LayoutBuildsForTests).IsEqualTo(1);

        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Down));
        picker.Paint(buffer, rect);
        await Assert.That(picker.LayoutBuildsForTests).IsEqualTo(2);
        picker.Paint(buffer, rect);
        await Assert.That(picker.LayoutBuildsForTests).IsEqualTo(2);

        picker.Paint(buffer, new Rect(2, 1, 50, 8));
        await Assert.That(picker.LayoutBuildsForTests).IsEqualTo(3);
    }

    [Test]
    public async Task CellLayout_Paint_ClipsToTarget_AndResolvesStyleRoles()
    {
        var card = new CellCard<SampleAction>(10);
        card.Text("abcdefghij", ChatPalette.Dim, styleRole: 7);

        CellLayout<SampleAction> layout = card.Build();
        var buffer = TestRender.Buffer(10, 2);
        var warning = new CellStyle(ChatPalette.Warning);
        layout.Paint(buffer, new Rect(0, 0, 4, 1), new RoleResolver(7, warning));

        string art = TestRender.Art(buffer);
        await Assert.That(art).Contains("abcd");
        await Assert.That(art).DoesNotContain("abcde");
        await Assert.That(buffer.Get(0, 0).Style == warning).IsTrue();
    }

    [Test]
    public async Task CellCard_ButtonRow_RegistersHitRegionsForEveryButton()
    {
        var card = new CellCard<SampleAction>(60);
        card.ButtonRow(
            [
                new CellButton<SampleAction>("y", "approve", SampleAction.Pick),
                new CellButton<SampleAction>("n", "deny", SampleAction.Other),
            ],
            ChatPalette.Dim);

        CellLayout<SampleAction> layout = card.Build();
        await Assert.That(layout.Spans[0].Text).IsEqualTo("[y] approve   [n] deny");
        await Assert.That(layout.HitRegions.Count).IsEqualTo(2);

        CellHitRegion<SampleAction> first = layout.HitRegions[0];
        CellHitRegion<SampleAction> second = layout.HitRegions[1];
        await Assert.That(layout.TryHit(first.Bounds.X, first.Bounds.Y, out SampleAction firstAction)).IsTrue();
        await Assert.That(firstAction).IsEqualTo(SampleAction.Pick);
        await Assert.That(layout.TryHit(second.Bounds.X + second.Bounds.Width - 1, second.Bounds.Y, out SampleAction secondAction)).IsTrue();
        await Assert.That(secondAction).IsEqualTo(SampleAction.Other);
        await Assert.That(layout.TryHit(second.Bounds.X, second.Bounds.Y + 1, out _)).IsFalse();
    }

    [Test]
    public async Task CellCard_Custom_ReceivesClippedCanvasAtLayoutOrigin()
    {
        var card = new CellCard<SampleAction>(6);
        var warning = new CellStyle(ChatPalette.Warning);
        card.Custom(canvas =>
        {
            canvas.SetText(0, 0, "cust", ChatPalette.Dim);
            canvas.SetRune(5, 0, new Rune('*'), ChatPalette.Dim);
            canvas.Fill(0, 1, 3, 1, warning);
        }, rows: 2);

        CellLayout<SampleAction> layout = card.Build();
        var buffer = TestRender.Buffer(8, 3);
        layout.Paint(buffer, new Rect(1, 1, 6, 2));

        string art = TestRender.Art(buffer);
        await Assert.That(art).Contains("cust");
        await Assert.That(buffer.Get(6, 1).Rune).IsEqualTo('*');
        await Assert.That(buffer.Get(1, 2).Style == warning).IsTrue();
    }

    [Test]
    public async Task CellLayout_Paint_SkipRows_ShiftsSpansRailsAndCustomCanvas()
    {
        var card = new CellCard<SampleAction>(8);
        card.Text("top", ChatPalette.Dim);
        card.Text("mid", ChatPalette.Dim);
        card.Rail(new Rune('|'), ChatPalette.Dim, height: 2, x: 7, y: 1);
        int customRow = card.Height;
        card.Custom(canvas => canvas.SetText(0, customRow, "custom", ChatPalette.Dim), rows: 1);
        card.Text("bottom", ChatPalette.Dim);

        CellLayout<SampleAction> layout = card.Build();
        var buffer = TestRender.Buffer(8, 3);
        layout.Paint(buffer, new Rect(0, 0, 8, 3), skipRows: 1);

        string art = TestRender.Art(buffer);
        await Assert.That(art).Contains("mid");
        await Assert.That(art).DoesNotContain("top");
        await Assert.That(art).Contains("custom");
        await Assert.That(buffer.Get(7, 1).Rune).IsEqualTo('|');
        await Assert.That(art).Contains("bottom");
    }

    [Test]
    public async Task KeyBindings_RoutesGestures_AndDerivesHintRows()
    {
        var keys = new KeyBindings<SampleAction>();
        keys.Bind(KeyGesture.ForChar('Y'), SampleAction.Pick, "y", "approve");
        keys.Bind(KeyGesture.ForChar('N'), SampleAction.Other, "n", "deny");
        keys.Bind(KeyGesture.ForKey(KeyCode.Enter), SampleAction.Pick);

        await Assert.That(keys.Count).IsEqualTo(3);
        await Assert.That(keys.Entries.Count).IsEqualTo(3);
        await Assert.That(keys.HintLine()).IsEqualTo("[y] approve   [n] deny");

        CellButton<SampleAction>[] buttons = keys.HintButtons();
        await Assert.That(buttons.Length).IsEqualTo(2);
        await Assert.That(buttons[0].Action).IsEqualTo(SampleAction.Pick);
        await Assert.That(buttons[1].Action).IsEqualTo(SampleAction.Other);

        keys.Bind(KeyGesture.ForChar('Y'), SampleAction.Other, "y", "approve");
        await Assert.That(keys.Count).IsEqualTo(3);
        await Assert.That(keys.HintLine()).IsEqualTo("[n] deny   [y] approve");

        KeyEvent y = KeyEvent.Char(new Rune('Y'));
        await Assert.That(keys.TryRoute(y, out SampleAction routed)).IsTrue();
        await Assert.That(routed).IsEqualTo(SampleAction.Other);
        await Assert.That(keys.TryRoute(KeyEvent.Simple(KeyCode.Enter), out SampleAction enter)).IsTrue();
        await Assert.That(enter).IsEqualTo(SampleAction.Pick);

        var release = new KeyEvent(
            KeyCode.Char,
            new Rune('Y'),
            KeyModifiers.None,
            KeyEventType.Release,
            isKittyEncoded: false);
        await Assert.That(keys.TryRoute(release, out _)).IsFalse();
        await Assert.That(keys.TryRoute(KeyEvent.Char(new Rune('Y'), KeyModifiers.Ctrl), out _)).IsFalse();
    }

    [Test]
    public async Task CellComponent_CachesLayoutByPropsAndWidth()
    {
        var component = new SampleComponent();
        var props = new SampleProps(2, "title");

        CellLayout<SampleAction> first = component.Layout(props, 20);
        CellLayout<SampleAction> second = component.Layout(props, 20);
        await Assert.That(ReferenceEquals(first, second)).IsTrue();
        await Assert.That(component.LayoutBuilds).IsEqualTo(1);
        await Assert.That(component.MeasureHeight(props, 20)).IsEqualTo(first.Height);

        _ = component.Layout(props, 30);
        await Assert.That(component.LayoutBuilds).IsEqualTo(2);

        _ = component.Layout(props with { Count = 3 }, 30);
        await Assert.That(component.LayoutBuilds).IsEqualTo(3);
    }

    [Test]
    public async Task KeyBindings_HintNote_AppearsBetweenBindings()
    {
        var keys = new KeyBindings<SampleAction>();
        keys.Bind(KeyGesture.ForChar('a'), SampleAction.Pick, "a", "pick");
        keys.Hint("type freely");
        keys.Bind(KeyGesture.ForKey(KeyCode.Enter), SampleAction.Other, "enter", "submit");

        await Assert.That(keys.HintLine(" · ")).IsEqualTo("[a] pick · type freely · [enter] submit");
        await Assert.That(keys.HintButtons().Length).IsEqualTo(2);
    }

    [Test]
    public async Task QuestionFormView_RepaintReusesLayout_UntilStateChanges()
    {
        var form = new QuestionFormView(
        [
            new QuestionItem("scope", "What to change?", [new("code"), new("tests")]),
        ]);
        var buffer = TestRender.Buffer(40, 8);
        form.Paint(TestRender.Ctx(buffer));
        form.Paint(TestRender.Ctx(buffer));
        await Assert.That(form.LayoutBuildsForTests).IsEqualTo(1);

        _ = form.MoveCursor(1);
        form.Paint(TestRender.Ctx(buffer));
        await Assert.That(form.LayoutBuildsForTests).IsEqualTo(2);

        _ = form.SelectQuestion(0);
        form.Paint(TestRender.Ctx(buffer));
        await Assert.That(form.LayoutBuildsForTests).IsEqualTo(2);
    }

    [Test]
    public async Task ContextBreakdownOverlay_RepaintReusesContentLayout()
    {
        var overlay = new ContextBreakdownOverlay();
        overlay.Show(new ContextBreakdownData(ContextTokensUsed: 2_500, ContextWindow: 10_000));
        var buffer = TestRender.Buffer(80, 24);
        overlay.Paint(buffer, new Rect(0, 0, 80, 24));
        overlay.Paint(buffer, new Rect(0, 0, 80, 24));
        await Assert.That(overlay.LayoutBuildsForTests).IsEqualTo(1);
    }

    [Test]
    public async Task SetupChecklistOverlay_RepaintReusesContentLayout_UntilModelChanges()
    {
        var overlay = new SetupChecklistOverlay();
        overlay.Show(SetupChecklistModel.Empty);
        var buffer = TestRender.Buffer(80, 24);
        overlay.Paint(buffer, new Rect(0, 0, 80, 24));
        overlay.Paint(buffer, new Rect(0, 0, 80, 24));
        await Assert.That(overlay.LayoutBuildsForTests).IsEqualTo(1);

        overlay.SetModel(SetupChecklistModel.Empty.WithCompletion(
            new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
            {
                [SetupTaskIds.ConfigFile] = true,
            }));
        overlay.Paint(buffer, new Rect(0, 0, 80, 24));
        await Assert.That(overlay.LayoutBuildsForTests).IsEqualTo(2);
        overlay.Paint(buffer, new Rect(0, 0, 80, 24));
        await Assert.That(overlay.LayoutBuildsForTests).IsEqualTo(2);
    }

    [Test]
    public async Task CompactionPillBlock_RepaintReusesLayout_UntilWidthChanges()
    {
        var pill = new CompactionPillBlock(12_000, 3_400);
        var buffer = TestRender.Buffer(50, 1);
        pill.Paint(TestRender.Ctx(buffer));
        pill.Paint(TestRender.Ctx(buffer));
        await Assert.That(pill.LayoutBuildsForTests).IsEqualTo(1);
        await Assert.That(pill.Measure(50).MinLines).IsEqualTo(1);
        await Assert.That(pill.CheapEstimate(50)).IsEqualTo(1);
        await Assert.That(pill.LayoutBuildsForTests).IsEqualTo(1);

        var narrow = TestRender.Buffer(12, 1);
        pill.Paint(TestRender.Ctx(narrow));
        await Assert.That(pill.LayoutBuildsForTests).IsEqualTo(2);
        await Assert.That(TestRender.Art(narrow)).DoesNotContain("tokens");
    }

    [Test]
    public async Task ApprovalGateView_RepaintReusesLayout_UntilStateChanges()
    {
        var gate = new ApprovalGateView("bash", "rm -rf build/");
        var buffer = TestRender.Buffer(40, 4);
        gate.Paint(TestRender.Ctx(buffer));
        gate.Paint(TestRender.Ctx(buffer));
        await Assert.That(gate.LayoutBuildsForTests).IsEqualTo(1);

        _ = gate.BeginReasonEntry();
        gate.Paint(TestRender.Ctx(buffer));
        await Assert.That(gate.LayoutBuildsForTests).IsEqualTo(2);
    }

    [Test]
    public async Task CellLayout_Paint_FillsUnderSpansAndClipsToTarget()
    {
        var card = new CellCard<SampleAction>(6);
        var fillStyle = new CellStyle(ChatPalette.Warning);
        card.Fill(0, 0, 6, 1, new Rune('.'), fillStyle);
        card.Text("hi", ChatPalette.Dim);
        CellLayout<SampleAction> layout = card.Build();
        var buffer = TestRender.Buffer(8, 2);

        layout.Paint(buffer, new Rect(1, 0, 4, 1));

        await Assert.That(buffer.Get(1, 0).Rune).IsEqualTo((int)'h');
        await Assert.That(buffer.Get(2, 0).Rune).IsEqualTo((int)'i');
        await Assert.That(buffer.Get(3, 0).Rune).IsEqualTo((int)'.');
        await Assert.That(buffer.Get(4, 0).Rune).IsEqualTo((int)'.');
        await Assert.That(buffer.Get(4, 0).Style == fillStyle).IsTrue();
        await Assert.That(buffer.Get(5, 0).Rune).IsEqualTo((int)' ');
    }

    [Test]
    public async Task ToastOverlay_RepaintReusesLayout_UntilContentChanges()
    {
        var overlay = new ToastOverlay();
        overlay.Show("saved");
        var buffer = TestRender.Buffer(40, 6);
        var rect = new Rect(0, 0, 40, 6);

        overlay.Paint(buffer, rect);
        overlay.Paint(buffer, rect);
        await Assert.That(overlay.LayoutBuildsForTests).IsEqualTo(1);

        overlay.Clear();
        overlay.Show("second");
        overlay.Paint(buffer, rect);
        await Assert.That(overlay.LayoutBuildsForTests).IsEqualTo(2);
        overlay.Paint(buffer, rect);
        await Assert.That(overlay.LayoutBuildsForTests).IsEqualTo(2);
        await Assert.That(TestRender.Art(buffer)).Contains("second");
    }

    [Test]
    public async Task ToastComponent_CachesLayoutByPropsAndWidth()
    {
        var component = new ToastComponent();
        var props = new ToastProps(
            ImmutableArray.Create(new ToastNotification("saved", ToastKind.Info)));
        CellLayout<ToastAction> first = component.Layout(props, 31);
        CellLayout<ToastAction> second = component.Layout(props, 31);
        await Assert.That(ReferenceEquals(first, second)).IsTrue();
        await Assert.That(component.LayoutBuilds).IsEqualTo(1);

        _ = component.Layout(props, 30);
        await Assert.That(component.LayoutBuilds).IsEqualTo(2);
    }

    [Test]
    public async Task SessionPickerOverlay_RepaintReusesLayout_UntilStateOrWidthChanges()
    {
        var now = new DateTimeOffset(2026, 1, 5, 12, 0, 0, TimeSpan.Zero);
        var state = new SessionPickerUiState { Clock = () => now };
        state.Scope = SessionListScope.AllProjects;
        var picker = new SessionPickerOverlay(state);
        picker.Show([
            new SessionPickerEntry("s1", "First", "/repo/a", LastActivityAt: now.AddMinutes(-5)),
            new SessionPickerEntry("s2", "Second", "/repo/a", LastActivityAt: now.AddMinutes(-3)),
        ]);
        var buffer = TestRender.Buffer(100, 24);
        var viewport = new Rect(0, 0, 100, 24);

        picker.Paint(buffer, viewport);
        picker.Paint(buffer, viewport);
        await Assert.That(picker.LayoutBuildsForTests).IsEqualTo(1);

        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Down));
        picker.Paint(buffer, viewport);
        await Assert.That(picker.LayoutBuildsForTests).IsEqualTo(2);
        picker.Paint(buffer, viewport);
        await Assert.That(picker.LayoutBuildsForTests).IsEqualTo(2);

        picker.State.SetQuery("First");
        picker.Paint(buffer, viewport);
        await Assert.That(picker.LayoutBuildsForTests).IsEqualTo(3);

        picker.Paint(buffer, new Rect(0, 0, 80, 24));
        await Assert.That(picker.LayoutBuildsForTests).IsEqualTo(4);
    }

    [Test]
    public async Task SessionPickerOverlay_ScopeHitRegion_TogglesScopeFromLayout()
    {
        var now = new DateTimeOffset(2026, 1, 5, 12, 0, 0, TimeSpan.Zero);
        var state = new SessionPickerUiState
        {
            Clock = () => now,
            CurrentProjectDirectory = "/repo/a",
        };
        var picker = new SessionPickerOverlay(state);
        picker.Show([
            new SessionPickerEntry("s1", "First", "/repo/a", LastActivityAt: now.AddMinutes(-5)),
            new SessionPickerEntry("s2", "Second", "/repo/b", LastActivityAt: now.AddMinutes(-3)),
        ]);
        var viewport = new Rect(0, 0, 100, 24);
        var buffer = TestRender.Buffer(100, 24);
        picker.Paint(buffer, viewport);
        Rect box = picker.ComputeBox(viewport);
        string header = TestRender.Art(buffer).Split('\n')[box.Y + 1];

        int allColumn = header.IndexOf("All projects", StringComparison.Ordinal);
        await Assert.That(allColumn > 0).IsTrue();
        await Assert.That(picker.TryHandleMouse(
            UnicodeWidth.Width(header.AsSpan(0, allColumn)),
            box.Y + 1)).IsTrue();
        await Assert.That(state.Scope).IsEqualTo(SessionListScope.AllProjects);

        picker.Paint(buffer, viewport);
        header = TestRender.Art(buffer).Split('\n')[box.Y + 1];
        int currentColumn = header.IndexOf("Current project", StringComparison.Ordinal);
        await Assert.That(currentColumn > 0).IsTrue();
        await Assert.That(picker.TryHandleMouse(
            UnicodeWidth.Width(header.AsSpan(0, currentColumn)),
            box.Y + 1)).IsTrue();
        await Assert.That(state.Scope).IsEqualTo(SessionListScope.Cwd);
    }

    [Test]
    public async Task CommandPaletteView_RepaintReusesLayout_UntilStateOrWidthChanges()
    {
        var palette = new CommandPaletteView();
        palette.Controller.Show([
            new CommandItem("q", "Quit", "leave"),
            new CommandItem("m", "Model", "switch"),
        ]);
        var buffer = TestRender.Buffer(40, 10);
        var rect = new Rect(0, 0, 40, 10);

        palette.Paint(buffer, rect);
        palette.Paint(buffer, rect);
        await Assert.That(palette.LayoutBuildsForTests).IsEqualTo(1);

        _ = palette.HandleKey(KeyEvent.Simple(KeyCode.Down));
        palette.Paint(buffer, rect);
        await Assert.That(palette.LayoutBuildsForTests).IsEqualTo(2);
        palette.Paint(buffer, rect);
        await Assert.That(palette.LayoutBuildsForTests).IsEqualTo(2);

        palette.Paint(buffer, new Rect(0, 0, 30, 10));
        await Assert.That(palette.LayoutBuildsForTests).IsEqualTo(3);
    }

    [Test]
    public async Task CellCard_Custom_PaintsInBuildOrderBetweenSpans()
    {
        var card = new CellCard<SampleAction>(4);
        card.TextAt("AAAA", ChatPalette.Dim, 0, 0, truncate: false);
        card.Custom(canvas => canvas.SetText(0, 0, "BB", ChatPalette.ToolArgs), rows: 0);
        card.TextAt("CC", ChatPalette.Dim, 0, 0, truncate: false);

        CellLayout<SampleAction> layout = card.Build(height: 1);
        var buffer = TestRender.Buffer(4, 1);
        layout.Paint(buffer, new Rect(0, 0, 4, 1));

        await Assert.That(TestRender.Art(buffer)).Contains("CCAA");
    }

    [Test]
    public async Task MarkupOverlay_RepaintReusesLayout_UntilSnapshotOrWidthChanges()
    {
        var overlay = new MarkupOverlay();
        overlay.Sync(MarkupOverlayState.Open("/tmp/a.png", "a.png", 800, 600, 0));
        var buffer = TestRender.Buffer(80, 24);
        var viewport = new Rect(0, 0, 80, 24);

        overlay.Paint(buffer, viewport);
        overlay.Paint(buffer, viewport);
        await Assert.That(overlay.LayoutBuildsForTests).IsEqualTo(1);

        MarkupOverlayState state = overlay.Snapshot with
        {
            Model = overlay.Snapshot.Model.Add(
                MarkupKind.Rectangle,
                NormalizedPoint.Create(0.2, 0.2),
                NormalizedPoint.Create(0.4, 0.4)),
        };
        overlay.Sync(state);
        overlay.Paint(buffer, viewport);
        await Assert.That(overlay.LayoutBuildsForTests).IsEqualTo(2);
        overlay.Paint(buffer, viewport);
        await Assert.That(overlay.LayoutBuildsForTests).IsEqualTo(2);

        overlay.Paint(buffer, new Rect(0, 0, 60, 24));
        await Assert.That(overlay.LayoutBuildsForTests).IsEqualTo(3);
    }

    [Test]
    public async Task ImageViewerOverlay_RepaintReusesLayout_UntilZoomOrWidthChanges()
    {
        var viewer = new ImageViewerOverlay();
        viewer.Show(new ImageBlock("shot.png", "image/png", 10, new byte[] { 1, 2, 3 }), null);
        var buffer = TestRender.Buffer(60, 20);
        var viewport = new Rect(0, 0, 60, 20);

        viewer.Paint(buffer, viewport);
        viewer.Paint(buffer, viewport);
        await Assert.That(viewer.LayoutBuildsForTests).IsEqualTo(1);

        viewer.ZoomIn();
        viewer.Paint(buffer, viewport);
        await Assert.That(viewer.LayoutBuildsForTests).IsEqualTo(2);
        viewer.Paint(buffer, viewport);
        await Assert.That(viewer.LayoutBuildsForTests).IsEqualTo(2);

        viewer.Paint(buffer, new Rect(0, 0, 50, 20));
        await Assert.That(viewer.LayoutBuildsForTests).IsEqualTo(3);
    }

    [Test]
    public async Task TabContextMenu_RepaintReusesLayout_UntilSelectionOrWidthChanges()
    {
        var menu = new TabContextMenu();
        menu.Show("s1", 2, 2);
        var buffer = TestRender.Buffer(40, 12);
        var viewport = new Rect(0, 0, 40, 12);

        menu.Paint(buffer, viewport);
        menu.Paint(buffer, viewport);
        await Assert.That(menu.LayoutBuildsForTests).IsEqualTo(1);

        _ = menu.HandleKey(KeyEvent.Simple(KeyCode.Down));
        menu.Paint(buffer, viewport);
        await Assert.That(menu.LayoutBuildsForTests).IsEqualTo(2);
        menu.Paint(buffer, viewport);
        await Assert.That(menu.LayoutBuildsForTests).IsEqualTo(2);

        menu.Paint(buffer, new Rect(0, 0, 14, 12));
        await Assert.That(menu.LayoutBuildsForTests).IsEqualTo(3);
    }

    [Test]
    public async Task TabContextMenu_HitRegion_ResolvesActionFromCachedLayout()
    {
        var menu = new TabContextMenu();
        menu.Show("s1", 2, 2);
        var viewport = new Rect(0, 0, 40, 12);
        Rect box = menu.ComputeBox(viewport);

        TabContextAction? hit = menu.HandleMousePress(box.X + 1, box.Y + 2, viewport);

        await Assert.That(hit.HasValue).IsTrue();
        await Assert.That(hit!.Value).IsEqualTo(TabContextAction.CloseOthers);
        await Assert.That(menu.Visible).IsFalse();
    }

    [Test]
    public async Task TabContextMenu_KeyBindings_NavigateAndActivate()
    {
        var menu = new TabContextMenu();
        menu.Show("s1", 2, 2);

        _ = menu.HandleKey(KeyEvent.Simple(KeyCode.Down));
        _ = menu.HandleKey(KeyEvent.Simple(KeyCode.Down));
        await Assert.That(menu.SelectedIndex).IsEqualTo(2);

        TabContextAction? action = menu.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(action.HasValue).IsTrue();
        await Assert.That(action!.Value).IsEqualTo(TabContextAction.CloseAll);
        await Assert.That(menu.Visible).IsFalse();
    }

    private static (int Column, int Row) FindText(string art, string needle)
    {
        string[] lines = art.Split('\n');
        for (int y = 0; y < lines.Length; y++)
        {
            int x = lines[y].IndexOf(needle, StringComparison.Ordinal);
            if (x >= 0)
            {
                return (x + Math.Min(2, needle.Length - 1), y);
            }
        }

        throw new InvalidOperationException($"'{needle}' not found in art");
    }

    [Test]
    public async Task ProviderAuthOverlay_RepaintReusesLayout_UntilStateOrWidthChanges()
    {
        var controller = new ProviderAuthController(HarborAppReducer.CreateStore());
        var overlay = new ProviderAuthOverlay(controller);
        overlay.Show([
            new ProviderAuthProvider("openrouter", "OpenRouter", "Router", true, KeyPageUrl: "https://openrouter.ai/keys"),
            new ProviderAuthProvider("ollama", "Ollama", "Local inference", false),
        ], "openrouter");
        var buffer = TestRender.Buffer(100, 30);
        var viewport = new Rect(0, 0, 100, 30);

        overlay.Paint(buffer, viewport);
        overlay.Paint(buffer, viewport);
        await Assert.That(overlay.LayoutBuildsForTests).IsEqualTo(1);

        _ = overlay.HandleKey(KeyEvent.Simple(KeyCode.Tab));
        overlay.Paint(buffer, viewport);
        await Assert.That(overlay.LayoutBuildsForTests).IsEqualTo(2);
        overlay.Paint(buffer, viewport);
        await Assert.That(overlay.LayoutBuildsForTests).IsEqualTo(2);

        overlay.Paint(buffer, new Rect(0, 0, 80, 24));
        await Assert.That(overlay.LayoutBuildsForTests).IsEqualTo(3);
    }

    [Test]
    public async Task ProviderAuthOverlay_HitRegions_ResolveActionsFromCachedLayout()
    {
        var controller = new ProviderAuthController(HarborAppReducer.CreateStore());
        var overlay = new ProviderAuthOverlay(controller);
        overlay.Show([
            new ProviderAuthProvider("openrouter", "OpenRouter", "Router", true, KeyPageUrl: "https://openrouter.ai/keys"),
            new ProviderAuthProvider("kilocode", "Kilo Code", "Gateway", true),
        ], "openrouter");
        var buffer = TestRender.Buffer(100, 30);
        var viewport = new Rect(0, 0, 100, 30);
        overlay.Paint(buffer, viewport);

        (int col, int row) = FindText(TestRender.Art(buffer), "kilocode");
        await Assert.That(overlay.TryHandleMouse(col, row)).IsTrue();
        await Assert.That(overlay.State.SelectedProviderId).IsEqualTo("kilocode");

        overlay.Paint(buffer, viewport);
        (col, row) = FindText(TestRender.Art(buffer), "+ Add provider");
        await Assert.That(overlay.TryHandleMouse(col, row)).IsTrue();
        overlay.Paint(buffer, viewport);
        await Assert.That(TestRender.Art(buffer)).Contains("Add a custom provider");
        await Assert.That(overlay.LayoutBuildsForTests).IsEqualTo(3);
    }

    [Test]
    public async Task DialogOverlay_RepaintReusesLayout_UntilStateOrWidthChanges()
    {
        var dialog = new DialogOverlay();
        dialog.ShowAlert("Hello", "worldbody");
        var buffer = TestRender.Buffer(48, 14);
        var viewport = new Rect(0, 0, 48, 14);

        dialog.Paint(buffer, viewport);
        dialog.Paint(buffer, viewport);
        await Assert.That(dialog.LayoutBuildsForTests).IsEqualTo(1);

        dialog.ShowPrompt("Auth", "Key:", string.Empty, "Next", "Cancel");
        dialog.Paint(buffer, viewport);
        await Assert.That(dialog.LayoutBuildsForTests).IsEqualTo(2);
        dialog.Paint(buffer, viewport);
        await Assert.That(dialog.LayoutBuildsForTests).IsEqualTo(2);

        dialog.Paint(buffer, new Rect(0, 0, 40, 12));
        await Assert.That(dialog.LayoutBuildsForTests).IsEqualTo(3);
    }

    [Test]
    public async Task ContextSidebarRail_RepaintReusesLayout_UntilStateOrWidthChanges()
    {
        var panel = new SideBarPanel("rail")
        {
            DisplayMode = ShellSidebarDisplayMode.ContextRail,
            State = new SideBarState(ContextWindow: 1000, ContextTokens: 500),
        };
        panel.Rect = new Rect(75, 0, 5, 24);
        var buffer = TestRender.Buffer(80, 24);

        panel.Paint(buffer);
        panel.Paint(buffer);
        await Assert.That(panel.RailLayoutBuildsForTests).IsEqualTo(1);

        panel.State = new SideBarState(ContextWindow: 1000, ContextTokens: 900);
        panel.Paint(buffer);
        await Assert.That(panel.RailLayoutBuildsForTests).IsEqualTo(2);
        panel.Paint(buffer);
        await Assert.That(panel.RailLayoutBuildsForTests).IsEqualTo(2);

        panel.Rect = new Rect(75, 0, 5, 10);
        panel.Paint(buffer);
        await Assert.That(panel.RailLayoutBuildsForTests).IsEqualTo(3);
    }

    [Test]
    public async Task ContextSidebarRail_HitRegion_ResolvesExpandFromCachedLayout()
    {
        var component = new ContextSidebarRailComponent();
        CellLayout<ContextSidebarRailAction> layout = component.Layout(
            new ContextSidebarRailProps(1000, 50, 20),
            5);

        await Assert.That(layout.TryHit(0, 0, out ContextSidebarRailAction top)).IsTrue();
        await Assert.That(top).IsEqualTo(ContextSidebarRailAction.Expand);
        await Assert.That(layout.TryHit(4, 19, out ContextSidebarRailAction bottom)).IsTrue();
        await Assert.That(bottom).IsEqualTo(ContextSidebarRailAction.Expand);
        await Assert.That(layout.TryHit(5, 0, out _)).IsFalse();
    }

    [Test]
    public async Task DialogSelectList_RepaintReusesLayout_UntilStateOrWidthChanges()
    {
        var list = new DialogSelectList();
        list.SetItems(["alpha", "bravo", "charlie"]);
        var buffer = TestRender.Buffer(40, 8);
        var rect = new Rect(0, 0, 40, 8);

        list.Paint(buffer, rect);
        list.Paint(buffer, rect);
        await Assert.That(list.LayoutBuildsForTests).IsEqualTo(1);

        list.Move(1);
        list.Paint(buffer, rect);
        await Assert.That(list.LayoutBuildsForTests).IsEqualTo(2);
        list.Paint(buffer, rect);
        await Assert.That(list.LayoutBuildsForTests).IsEqualTo(2);

        list.Paint(buffer, new Rect(0, 0, 30, 8));
        await Assert.That(list.LayoutBuildsForTests).IsEqualTo(3);

        list.SetItems(["alpha", "bravo", "charlie"]);
        list.Paint(buffer, new Rect(0, 0, 30, 8));
        await Assert.That(list.LayoutBuildsForTests).IsEqualTo(4);
    }

    [Test]
    public async Task DialogSelectList_ExternalState_ReusesLayoutUntilSelectionChanges()
    {
        string[] items = new string[12];
        for (int i = 0; i < items.Length; i++)
        {
            items[i] = "Option " + i.ToString("00", System.Globalization.CultureInfo.InvariantCulture);
        }

        var list = new DialogSelectList();
        list.SetItems(items);
        list.State.MoveTo(5);
        var buffer = TestRender.Buffer(40, 3);
        var rect = new Rect(0, 0, 40, 3);

        list.Paint(buffer, rect, list.State);
        list.Paint(buffer, rect, list.State);
        await Assert.That(list.LayoutBuildsForTests).IsEqualTo(1);

        list.State.MoveBy(1);
        list.Paint(buffer, rect, list.State);
        await Assert.That(list.LayoutBuildsForTests).IsEqualTo(2);
        list.Paint(buffer, rect, list.State);
        await Assert.That(list.LayoutBuildsForTests).IsEqualTo(2);
    }

    [Test]
    public async Task ShellSidebar_RepaintReusesLayout_UntilStateOrWidthChanges()
    {
        var layout = new ShellSidebarLayout();
        var buffer = TestRender.Buffer(120, 24);
        var rect = new Rect(0, 0, 28, 24);
        var state = new ShellSidebarState(
            Sessions: [new ShellSessionRow("s1", "First", "1m", IsOpenTab: true)],
            SelectedIndex: 2,
            IsFocused: true,
            Hint: "Sidebar: Enter open");
        ShellHeaderState header = ShellHeaderState.Empty;
        ShellChromeConfig config = ShellChromeConfig.Default;

        layout.Paint(buffer, rect, ShellSidebarDisplayMode.Expanded, state, header, config);
        layout.Paint(buffer, rect, ShellSidebarDisplayMode.Expanded, state, header, config);
        await Assert.That(layout.LayoutBuildsForTests).IsEqualTo(1);
        _ = layout.HitTest(rect, ShellSidebarDisplayMode.Expanded, state, 4, 4, config.ShowHints, config.Side);
        await Assert.That(layout.LayoutBuildsForTests).IsEqualTo(1);

        var headerRect = new Rect(0, 0, 80, 1);
        layout.Paint(buffer, headerRect, ShellSidebarDisplayMode.Header, ShellSidebarState.Empty, header, config);
        _ = layout.HitTestHeader(headerRect, header, 10, 0);
        layout.Paint(buffer, headerRect, ShellSidebarDisplayMode.Header, ShellSidebarState.Empty, header, config);
        await Assert.That(layout.LayoutBuildsForTests).IsEqualTo(2);

        var railRect = new Rect(0, 0, 5, 24);
        layout.Paint(buffer, railRect, ShellSidebarDisplayMode.Rail, state, header, config);
        _ = layout.HitTest(railRect, ShellSidebarDisplayMode.Rail, state, 2, 4, config.ShowHints, config.Side);
        layout.Paint(buffer, railRect, ShellSidebarDisplayMode.Rail, state, header, config);
        await Assert.That(layout.LayoutBuildsForTests).IsEqualTo(3);

        var changed = state with { SelectedIndex = 3 };
        layout.Paint(buffer, rect, ShellSidebarDisplayMode.Expanded, changed, header, config);
        await Assert.That(layout.LayoutBuildsForTests).IsEqualTo(4);
        layout.Paint(buffer, rect, ShellSidebarDisplayMode.Expanded, changed, header, config);
        await Assert.That(layout.LayoutBuildsForTests).IsEqualTo(4);

        layout.Paint(buffer, new Rect(0, 0, 22, 24), ShellSidebarDisplayMode.Expanded, changed, header, config);
        await Assert.That(layout.LayoutBuildsForTests).IsEqualTo(5);
    }

    [Test]
    public async Task ShellSidebar_HitRegions_ResolveActionsFromCachedLayout()
    {
        var component = new ShellSidebarComponent();
        var state = new ShellSidebarState(
            Sessions:
            [
                new ShellSessionRow("s1", "First", "1m", IsOpenTab: true),
                new ShellSessionRow("s2", "Second", "2m"),
            ]);
        var props = new ShellSidebarProps(
            ShellSidebarDisplayMode.Expanded,
            state,
            ShellHeaderState.Empty,
            true,
            SidebarSide.Left,
            14,
            TerminalColorPalette.Current);
        CellLayout<ShellSidebarHit> layout = component.Layout(in props, 28);

        await Assert.That(layout.TryHit(4, 1, out ShellSidebarHit newHit)).IsTrue();
        await Assert.That(newHit.Zone).IsEqualTo(ShellSidebarZone.NewSession);
        await Assert.That(layout.TryHit(26, 4, out ShellSidebarHit closeHit)).IsTrue();
        await Assert.That(closeHit.Zone).IsEqualTo(ShellSidebarZone.SessionClose);
        await Assert.That(closeHit.Id).IsEqualTo("s1");
        await Assert.That(layout.TryHit(4, 4, out ShellSidebarHit rowHit)).IsTrue();
        await Assert.That(rowHit.Zone).IsEqualTo(ShellSidebarZone.Session);
        await Assert.That(rowHit.Id).IsEqualTo("s1");
        await Assert.That(layout.TryHit(26, 5, out ShellSidebarHit openRowHit)).IsTrue();
        await Assert.That(openRowHit.Zone).IsEqualTo(ShellSidebarZone.Session);
        await Assert.That(openRowHit.Id).IsEqualTo("s2");

        var railProps = new ShellSidebarProps(
            ShellSidebarDisplayMode.Rail,
            state,
            ShellHeaderState.Empty,
            false,
            SidebarSide.Left,
            14,
            TerminalColorPalette.Current);
        CellLayout<ShellSidebarHit> rail = component.Layout(in railProps, 5);
        await Assert.That(rail.TryHit(1, 4, out ShellSidebarHit railHit)).IsTrue();
        await Assert.That(railHit.Zone).IsEqualTo(ShellSidebarZone.SessionsPicker);
        await Assert.That(rail.TryHit(4, 1, out _)).IsFalse();
        await Assert.That(rail.TryHit(1, 18, out _)).IsFalse();
    }

    [Test]
    public async Task SettingsWindow_RepaintReusesLayout_UntilStateOrWidthChanges()
    {
        var controller = new SettingsController(new TestSettingsStore(), applyTheme: false);
        var window = new SettingsWindow(controller);
        window.Open();
        var buffer = TestRender.Buffer(110, 34);
        var viewport = new Rect(0, 0, 110, 34);

        window.Paint(buffer, viewport);
        window.Paint(buffer, viewport);
        await Assert.That(window.LayoutBuildsForTests).IsEqualTo(1);

        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down));
        window.Paint(buffer, viewport);
        await Assert.That(window.LayoutBuildsForTests).IsEqualTo(2);
        window.Paint(buffer, viewport);
        await Assert.That(window.LayoutBuildsForTests).IsEqualTo(2);

        window.Paint(buffer, new Rect(0, 0, 80, 34));
        await Assert.That(window.LayoutBuildsForTests).IsEqualTo(3);
        window.Paint(buffer, new Rect(0, 0, 80, 34));
        await Assert.That(window.LayoutBuildsForTests).IsEqualTo(3);

        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Right));
        window.Paint(buffer, new Rect(0, 0, 80, 34));
        await Assert.That(window.LayoutBuildsForTests).IsEqualTo(4);
    }

    [Test]
    public async Task SettingsWindow_HitRegions_ResolveActionsFromCachedLayout()
    {
        var component = new SettingsWindowComponent();
        var snapshot = new SettingsWindowSnapshot
        {
            Height = 20,
            Heading = "SETTINGS › General",
            CategoryTitles = new[] { "General", "Appearance" },
            CategoryIndex = 0,
            FocusOnControls = true,
            ControlIndex = 0,
            ControlCount = 1,
            RowLabels = new[] { "Model" },
            RowControlTexts = new[] { "‹ hy3:free ›" },
            Rows = new[]
            {
                new SettingsRow(SettingsRowKind.Header, 0, "Session"),
                new SettingsRow(SettingsRowKind.Control, 0, string.Empty),
            },
        };
        CellLayout<SettingsWindowAction> layout = component.Layout(new SettingsWindowProps(snapshot), 60);

        await Assert.That(layout.TryHit(23, 1, out SettingsWindowAction search)).IsTrue();
        await Assert.That(search.Kind).IsEqualTo(SettingsWindowActionKind.Search);
        await Assert.That(layout.TryHit(3, 3, out SettingsWindowAction category)).IsTrue();
        await Assert.That(category.Kind).IsEqualTo(SettingsWindowActionKind.Category);
        await Assert.That(category.Index).IsEqualTo(1);
        await Assert.That(layout.TryHit(24, 4, out SettingsWindowAction left)).IsTrue();
        await Assert.That(left.Kind).IsEqualTo(SettingsWindowActionKind.Control);
        await Assert.That(left.Index).IsEqualTo(0);
        await Assert.That(left.Delta).IsEqualTo(-1);
        await Assert.That(layout.TryHit(45, 4, out SettingsWindowAction right)).IsTrue();
        await Assert.That(right.Kind).IsEqualTo(SettingsWindowActionKind.Control);
        await Assert.That(right.Index).IsEqualTo(0);
        await Assert.That(right.Delta).IsEqualTo(1);
    }

    [Test]
    public async Task FloatingTerminalPane_RepaintReusesLayout_UntilLinesOrBoxChanges()
    {
        var controller = new FloatingTerminalController();
        var layer = new FloatingTerminalOverlayLayer(controller);
        var viewport = new Rect(0, 0, 60, 20);
        layer.Sync(viewport);
        controller.Attach();

        FloatingTerminalSession session = controller.Session!;
        session.AppendOutput("hello from pane");
        var buffer = TestRender.Buffer(60, 20);
        layer.Paint(buffer, viewport);
        layer.Paint(buffer, viewport);
        await Assert.That(layer.LayoutBuildsForTests).IsEqualTo(1);

        int revision = session.Revision;
        session.AppendOutput("next line");
        await Assert.That(session.Revision).IsEqualTo(revision + 1);
        layer.Paint(buffer, viewport);
        await Assert.That(layer.LayoutBuildsForTests).IsEqualTo(2);
        layer.Paint(buffer, viewport);
        await Assert.That(layer.LayoutBuildsForTests).IsEqualTo(2);

        int beforeEnter = session.Revision;
        await Assert.That(controller.FeedKey(KeyEvent.Simple(KeyCode.Enter))).IsTrue();
        await Assert.That(session.Revision).IsGreaterThan(beforeEnter);
        layer.Paint(buffer, viewport);
        await Assert.That(layer.LayoutBuildsForTests).IsEqualTo(3);

        layer.Sync(new Rect(0, 0, 40, 20));
        layer.Paint(buffer, new Rect(0, 0, 40, 20));
        await Assert.That(layer.LayoutBuildsForTests).IsEqualTo(4);
        layer.Paint(buffer, new Rect(0, 0, 40, 20));
        await Assert.That(layer.LayoutBuildsForTests).IsEqualTo(4);
    }

    [Test]
    public async Task SessionTabStrip_RepaintReusesLayout_UntilPlanHoverOrWidthChanges()
    {
        MotionPreference.SetOverrideForTests(false);
        try
        {
            var sidA = Harbor.Abstractions.Models.Identifiers.SessionId.Create("a");
            var sidB = Harbor.Abstractions.Models.Identifiers.SessionId.Create("b");
            var strip = new TabStripState
            {
                Tabs = ImmutableArray.Create(
                    new SessionTab(sidA, "alpha"),
                    new SessionTab(sidB, "beta")),
                ActiveTabId = sidA,
            };
            var panel = WidgetFixtures.StripPanel(strip);
            var buffer = TestRender.Buffer(60, 2);
            var tree = new LayoutTree();
            tree.AddRoot(panel);
            tree.Solve(60, 2);

            panel.Paint(buffer);
            panel.Paint(buffer);
            await Assert.That(panel.LayoutBuildsForTests).IsEqualTo(1);

            await Assert.That(panel.HoverAt(panel.LastPlan.Cells[0].X)).IsTrue();
            panel.Paint(buffer);
            await Assert.That(panel.LayoutBuildsForTests).IsEqualTo(2);
            panel.Paint(buffer);
            await Assert.That(panel.LayoutBuildsForTests).IsEqualTo(2);

            panel.Strip = strip with { ActiveTabId = sidB };
            panel.Paint(buffer);
            await Assert.That(panel.LayoutBuildsForTests).IsEqualTo(3);
            panel.Paint(buffer);
            await Assert.That(panel.LayoutBuildsForTests).IsEqualTo(3);

            tree.Solve(40, 2);
            panel.Paint(buffer);
            await Assert.That(panel.LayoutBuildsForTests).IsEqualTo(4);
            panel.Paint(buffer);
            await Assert.That(panel.LayoutBuildsForTests).IsEqualTo(4);
        }
        finally
        {
            MotionPreference.SetOverrideForTests(null);
        }
    }

    [Test]
    public async Task SessionTabStrip_HitRegions_ResolveTabsAndNewSession()
    {
        var sidA = Harbor.Abstractions.Models.Identifiers.SessionId.Create("a");
        var sidB = Harbor.Abstractions.Models.Identifiers.SessionId.Create("b");
        var strip = new TabStripState
        {
            Tabs = ImmutableArray.Create(
                new SessionTab(sidA, "alpha"),
                new SessionTab(sidB, "beta")),
            ActiveTabId = sidA,
        };
        TabStripPlan plan = new TabStripLayout().Plan(strip, 60);
        var component = new SessionTabStripComponent();
        var props = new SessionTabStripProps(
            plan,
            LayoutSerial: 1,
            Height: 2,
            HoverTab: -1,
            HoverClose: false,
            HoverNewSession: false,
            ReducedMotion: false,
            SettleLevels: new double[plan.Cells.Length]);
        CellLayout<TabStripAction> layout = component.Layout(in props, 60);

        TabCell second = plan.Cells[1];
        await Assert.That(layout.TryHit(second.X + 1, 0, out TabStripAction tab)).IsTrue();
        await Assert.That(tab.Kind).IsEqualTo(TabStripActionKind.Tab);
        await Assert.That(tab.Index).IsEqualTo(1);
        await Assert.That(layout.TryHit(second.CloseX, 0, out TabStripAction close)).IsTrue();
        await Assert.That(close.Kind).IsEqualTo(TabStripActionKind.Tab);
        await Assert.That(close.Index).IsEqualTo(1);
        await Assert.That(layout.TryHit(plan.NewSessionX, 0, out TabStripAction plus)).IsTrue();
        await Assert.That(plus.Kind).IsEqualTo(TabStripActionKind.NewSession);
        await Assert.That(layout.TryHit(plan.Cells[1].X + plan.Cells[1].Width, 0, out _)).IsFalse();
        await Assert.That(layout.Rails.Count).IsEqualTo(1);
        await Assert.That(layout.Rails[0].Y).IsEqualTo(1);
        await Assert.That(layout.Rails[0].Width).IsEqualTo(plan.Cells[0].Width);
    }

    [Test]
    public async Task ComposerCard_RepaintReusesLayout_UntilPropsOrWidthChanges()
    {
        var component = new ComposerCardComponent();
        var props = new ComposerCardProps(Height: 5, Focused: true, Title: "INPUT");
        CellLayout<ComposerCardAction> first = component.Layout(in props, 30);

        await Assert.That(first.Height).IsEqualTo(5);
        await Assert.That(first.Fills.Count).IsEqualTo(2);
        await Assert.That(component.LayoutBuilds).IsEqualTo(1);
        await Assert.That(ReferenceEquals(component.Layout(in props, 30), first)).IsTrue();
        await Assert.That(component.LayoutBuilds).IsEqualTo(1);

        props = props with { Title = "NEXT" };
        _ = component.Layout(in props, 30);
        await Assert.That(component.LayoutBuilds).IsEqualTo(2);

        props = props with { Badge = "READY", HasBadgeStyle = true, BadgeStyle = ChatPalette.Dim };
        _ = component.Layout(in props, 30);
        await Assert.That(component.LayoutBuilds).IsEqualTo(3);

        props = props with { Focused = false };
        _ = component.Layout(in props, 30);
        await Assert.That(component.LayoutBuilds).IsEqualTo(4);
        _ = component.Layout(in props, 30);
        await Assert.That(component.LayoutBuilds).IsEqualTo(4);

        _ = component.Layout(in props, 32);
        await Assert.That(component.LayoutBuilds).IsEqualTo(5);
    }

    [Test]
    public async Task ComposerCardSurface_RepaintReusesLayout_UntilFocusedOrSizeChanges()
    {
        var component = new ComposerCardSurfaceComponent();
        var props = new ComposerCardSurfaceProps(Focused: true, Height: 5);
        CellLayout<ComposerCardAction> first = component.Layout(in props, 24);

        await Assert.That(first.Fills.Count).IsEqualTo(1);
        await Assert.That(first.Rails.Count).IsEqualTo(3);
        await Assert.That(component.LayoutBuilds).IsEqualTo(1);
        await Assert.That(ReferenceEquals(component.Layout(in props, 24), first)).IsTrue();
        await Assert.That(component.LayoutBuilds).IsEqualTo(1);

        props = props with { Focused = false };
        _ = component.Layout(in props, 24);
        await Assert.That(component.LayoutBuilds).IsEqualTo(2);

        props = props with { Height = 6 };
        _ = component.Layout(in props, 24);
        await Assert.That(component.LayoutBuilds).IsEqualTo(3);
        _ = component.Layout(in props, 24);
        await Assert.That(component.LayoutBuilds).IsEqualTo(3);

        _ = component.Layout(in props, 26);
        await Assert.That(component.LayoutBuilds).IsEqualTo(4);
    }

    [Test]
    public async Task ComposerPanel_CardPaintReusesLayout_UntilFocusOrWidthChanges()
    {
        var panel = new ComposerPanel("composer", new ComposerController(), minWidth: 8, minHeight: 3)
        {
            ShowChrome = true,
            ShowCard = true,
            WindowFocused = true,
        };
        panel.Rect = new Rect(0, 0, 40, 8);
        var buffer = TestRender.Buffer(40, 8);
        panel.Paint(buffer);
        panel.Paint(buffer);
        await Assert.That(panel.CardLayoutBuildsForTests).IsEqualTo(1);

        panel.WindowFocused = false;
        panel.Paint(buffer);
        await Assert.That(panel.CardLayoutBuildsForTests).IsEqualTo(2);
        panel.Paint(buffer);
        await Assert.That(panel.CardLayoutBuildsForTests).IsEqualTo(2);

        panel.Rect = new Rect(0, 0, 44, 8);
        var wider = TestRender.Buffer(44, 8);
        panel.Paint(wider);
        await Assert.That(panel.CardLayoutBuildsForTests).IsEqualTo(3);
        panel.Paint(wider);
        await Assert.That(panel.CardLayoutBuildsForTests).IsEqualTo(3);
    }

    [Test]
    public async Task WelcomeInputCard_RepaintReusesCardSurfaceLayout_UntilFocusChanges()
    {
        var card = new WelcomeInputCard();
        var composer = new ComposerController();
        var buffer = TestRender.Buffer(120, 36);
        var area = new Rect(0, 0, 120, 36);
        WelcomeInputProjection input = WelcomeInputProjection.Default;

        card.Paint(buffer, area, composer, input);
        card.Paint(buffer, area, composer, input);
        await Assert.That(card.CardLayoutBuildsForTests).IsEqualTo(1);

        input = input with { Focused = false };
        card.Paint(buffer, area, composer, input);
        await Assert.That(card.CardLayoutBuildsForTests).IsEqualTo(2);
        card.Paint(buffer, area, composer, input);
        await Assert.That(card.CardLayoutBuildsForTests).IsEqualTo(2);
    }

    [Test]
    [NotInParallel("alloc-tripwire")]
    public async Task ComposerCard_SteadyPaint_IsAllocationFree()
    {
        var card = new ComposerCardComponent();
        var surface = new ComposerCardSurfaceComponent();
        var cardBuffer = TestRender.Buffer(40, 8);
        var surfaceBuffer = TestRender.Buffer(24, 5);
        var cardRect = new Rect(0, 0, 40, 8);
        var surfaceRect = new Rect(0, 0, 24, 5);
        var cardProps = new ComposerCardProps(
            Height: 8,
            Focused: true,
            Title: PanelChrome.ComposerTitle,
            Badge: "READY",
            HasBadgeStyle: true,
            BadgeStyle: ChatPalette.Dim,
            QueuedText: "⏳ 1 queued",
            HasQueuedStyle: true,
            QueuedStyle: ChatPalette.ToolRunning);
        var surfaceProps = new ComposerCardSurfaceProps(Focused: true, Height: 5);

        for (int i = 0; i < 16; i++)
        {
            card.Layout(in cardProps, 40).Paint(cardBuffer, cardRect);
            surface.Layout(in surfaceProps, 24).Paint(surfaceBuffer, surfaceRect);
        }

        GC.WaitForPendingFinalizers();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
        {
            card.Layout(in cardProps, 40).Paint(cardBuffer, cardRect);
            surface.Layout(in surfaceProps, 24).Paint(surfaceBuffer, surfaceRect);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        await Assert.That(allocated).IsEqualTo(0);
    }

    [Test]
    [NotInParallel("alloc-tripwire")]
    public async Task ComposerPanel_SteadyCardPaint_IsAllocationFree()
    {
        var panel = new ComposerPanel("composer", new ComposerController(), minWidth: 8, minHeight: 3)
        {
            ShowChrome = true,
            ShowCard = true,
            WindowFocused = true,
        };
        panel.Rect = new Rect(0, 0, 40, 8);
        var buffer = TestRender.Buffer(40, 8);

        for (int i = 0; i < 16; i++)
        {
            panel.Paint(buffer);
        }

        GC.WaitForPendingFinalizers();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
        {
            panel.Paint(buffer);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        await Assert.That(allocated).IsEqualTo(0);
    }

    [Test]
    public async Task SideBar_RepaintReusesLayout_UntilStateWidthOrThemeChanges()
    {
        var component = new SideBarComponent();
        SideBarProps props = SideBarView.PropsOf(SideBarState.Empty, SideBarSlotsSnapshot.Empty, 24);
        CellLayout<SideBarAction> first = component.Layout(in props, 42);

        await Assert.That(first.Height).IsEqualTo(24);
        await Assert.That(component.LayoutBuilds).IsEqualTo(1);
        await Assert.That(ReferenceEquals(component.Layout(in props, 42), first)).IsTrue();
        await Assert.That(component.LayoutBuilds).IsEqualTo(1);

        props = SideBarView.PropsOf(
            new SideBarState(SessionTitle: "Fix the parser", Model: "kilocode/hy3"),
            SideBarSlotsSnapshot.Empty,
            24);
        _ = component.Layout(in props, 42);
        await Assert.That(component.LayoutBuilds).IsEqualTo(2);
        _ = component.Layout(in props, 42);
        await Assert.That(component.LayoutBuilds).IsEqualTo(2);

        _ = component.Layout(in props, 36);
        await Assert.That(component.LayoutBuilds).IsEqualTo(3);

        props = props with { Theme = HarborTheme.HarborLight };
        _ = component.Layout(in props, 36);
        await Assert.That(component.LayoutBuilds).IsEqualTo(4);
        _ = component.Layout(in props, 36);
        await Assert.That(component.LayoutBuilds).IsEqualTo(4);
    }

    [Test]
    public async Task SideBarPanel_RepaintReusesLayout_AndRefreshesChangedSlotLines()
    {
        var panel = new SideBarPanel("sidebar")
        {
            DisplayMode = ShellSidebarDisplayMode.Context,
            State = new SideBarState(SessionTitle: "session", Model: "m", TokensIn: 1000),
        };
        panel.Rect = new Rect(0, 0, 42, 24);
        var buffer = TestRender.Buffer(42, 24);

        panel.Paint(buffer);
        panel.Paint(buffer);
        await Assert.That(panel.SidebarLayoutBuildsForTests).IsEqualTo(1);

        panel.State = panel.State with { Model = "next-model" };
        panel.Paint(buffer);
        await Assert.That(panel.SidebarLayoutBuildsForTests).IsEqualTo(2);
        panel.Paint(buffer);
        await Assert.That(panel.SidebarLayoutBuildsForTests).IsEqualTo(2);

        var lines = new SideBarLine[] { new("plugin-line", "v1") };
        int calls = 0;
        panel.Slots = [new SideBarSlot("PLUGINS", _ =>
        {
            calls++;
            return lines;
        })];
        panel.Paint(buffer);
        await Assert.That(panel.SidebarLayoutBuildsForTests).IsEqualTo(3);
        await Assert.That(calls).IsEqualTo(1);
        await Assert.That(TestRender.Art(buffer)).Contains("v1");

        panel.Paint(buffer);
        await Assert.That(panel.SidebarLayoutBuildsForTests).IsEqualTo(3);
        await Assert.That(calls).IsEqualTo(2);

        lines[0] = new SideBarLine("plugin-line", "v2");
        panel.Paint(buffer);
        await Assert.That(panel.SidebarLayoutBuildsForTests).IsEqualTo(4);
        await Assert.That(TestRender.Art(buffer)).Contains("v2");

        panel.Rect = new Rect(0, 0, 36, 24);
        var narrow = TestRender.Buffer(36, 24);
        panel.Paint(narrow);
        await Assert.That(panel.SidebarLayoutBuildsForTests).IsEqualTo(5);
        panel.Paint(narrow);
        await Assert.That(panel.SidebarLayoutBuildsForTests).IsEqualTo(5);
    }

    [Test]
    [NotInParallel("alloc-tripwire")]
    public async Task SideBarPanel_SteadyPaint_IsAllocationFree()
    {
        var files = new List<string>();
        for (int i = 0; i < 30; i++)
        {
            files.Add("src/File" + i + ".cs");
        }

        var state = new SideBarState(
            SessionTitle: "Fix the parser",
            SessionId: "0123456789abcdef",
            Model: "kilocode/tencent/hy3:free",
            TokensIn: 12_345,
            TokensOut: 678,
            CostUsd: 0.0123,
            ModifiedFiles: files,
            LspErrors: 2,
            LspWarnings: 5,
            McpServers:
            [
                new McpServerStatus("git", McpServerState.Connected),
                new McpServerStatus("fs", McpServerState.Error),
            ],
            Agent: "code",
            MessageCount: 12,
            ContextWindow: 10_000,
            TokensCacheRead: 500,
            TraceErrors: 2,
            TraceDebug: 3,
            Directory: "src/Harbor.Tui.CellForge",
            ContextTokens: 8100);
        var panel = new SideBarPanel("sidebar")
        {
            DisplayMode = ShellSidebarDisplayMode.Context,
            State = state,
        };
        panel.Rect = new Rect(0, 0, 42, 20);
        var buffer = TestRender.Buffer(42, 20);

        for (int i = 0; i < 100; i++)
        {
            panel.Paint(buffer);
        }

        GC.WaitForPendingFinalizers();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
        {
            panel.Paint(buffer);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        await Assert.That(allocated).IsEqualTo(0)
            .Because("steady sidebar paint reads the cached section/slot/scrollbar layout");
    }

    [Test]
    public async Task StatusPanel_RepaintReusesLayout_UntilPropsWidthOrHintChange()
    {
        var status = new StatusViewModel { Model = "m", Mode = StatusBarMode.Running };
        status.SetContext(4300, 10_000);
        var panel = new StatusPanel("status", status, minWidth: 10, minHeight: 1)
        {
            ShowChrome = true,
            FixedTick = 0,
        };
        panel.Rect = new Rect(0, 0, 80, 1);
        var buffer = TestRender.Buffer(80, 1);

        panel.Paint(buffer);
        panel.Paint(buffer);
        await Assert.That(panel.LayoutBuildsForTests).IsEqualTo(1);

        panel.FixedTick = 1;
        panel.Paint(buffer);
        await Assert.That(panel.LayoutBuildsForTests).IsEqualTo(1);

        status.Model = "next-model";
        panel.Paint(buffer);
        await Assert.That(panel.LayoutBuildsForTests).IsEqualTo(2);
        panel.Paint(buffer);
        await Assert.That(panel.LayoutBuildsForTests).IsEqualTo(2);

        panel.Rect = new Rect(0, 0, 60, 1);
        var narrow = TestRender.Buffer(60, 1);
        panel.Paint(narrow);
        await Assert.That(panel.LayoutBuildsForTests).IsEqualTo(3);
        panel.Paint(narrow);
        await Assert.That(panel.LayoutBuildsForTests).IsEqualTo(3);

        panel.ShellHint = "hover hint";
        panel.Paint(narrow);
        await Assert.That(panel.LayoutBuildsForTests).IsEqualTo(4);
        panel.Paint(narrow);
        await Assert.That(panel.LayoutBuildsForTests).IsEqualTo(4);
    }

    [Test]
    [NotInParallel("alloc-tripwire")]
    public async Task StatusPanel_SteadyPaint_IsAllocationFree()
    {
        var status = new StatusViewModel { Model = "kilocode/hy3", Mode = StatusBarMode.Running };
        status.SetContext(4300, 10_000);
        status.SetUsage(12_400, 5_200, 0.0021m);
        status.SetCache(500, 500, 0);
        var panel = new StatusPanel("status", status, minWidth: 10, minHeight: 1)
        {
            ShowChrome = true,
        };
        panel.Rect = new Rect(0, 0, 100, 1);
        var buffer = TestRender.Buffer(100, 1);

        for (int i = 0; i < 16; i++)
        {
            panel.Paint(buffer);
        }

        await Assert.That(panel.LayoutBuildsForTests).IsEqualTo(1);

        GC.WaitForPendingFinalizers();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
        {
            panel.Paint(buffer);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        await Assert.That(allocated).IsEqualTo(0)
            .Because("steady status paint reuses the cached row layout and immutable segment snapshot");
    }

    [Test]
    public async Task WelcomeSplashFooter_RepaintReusesLayout_UntilPropsOrWidthChanges()
    {
        var component = new WelcomeSplashFooterComponent();
        var props = new WelcomeSplashFooterProps(
            Banner: "Harbor — modular AI coding agent [cellforge]",
            ModelLine: "model: mock/test",
            Compact: false);
        CellLayout<WelcomeSplashFooterAction> first = component.Layout(in props, 60);

        await Assert.That(first.Height).IsEqualTo(WelcomeSplashFooterComponent.Height);
        await Assert.That(component.LayoutBuilds).IsEqualTo(1);
        await Assert.That(ReferenceEquals(component.Layout(in props, 60), first)).IsTrue();
        await Assert.That(component.LayoutBuilds).IsEqualTo(1);

        props = props with { ModelLine = "model: next" };
        _ = component.Layout(in props, 60);
        await Assert.That(component.LayoutBuilds).IsEqualTo(2);
        _ = component.Layout(in props, 60);
        await Assert.That(component.LayoutBuilds).IsEqualTo(2);

        props = props with { Banner = "next banner" };
        _ = component.Layout(in props, 60);
        await Assert.That(component.LayoutBuilds).IsEqualTo(3);

        props = props with { Compact = true };
        _ = component.Layout(in props, 60);
        await Assert.That(component.LayoutBuilds).IsEqualTo(4);

        _ = component.Layout(in props, 64);
        await Assert.That(component.LayoutBuilds).IsEqualTo(5);
    }

    [Test]
    public async Task WelcomeSplashFooter_PaintsCenteredBannerAndCheatRows()
    {
        var component = new WelcomeSplashFooterComponent();
        var props = new WelcomeSplashFooterProps(
            Banner: "Harbor — modular AI coding agent [cellforge]",
            ModelLine: "model: mock/test",
            Compact: false);
        const int width = 60;
        var buffer = TestRender.Buffer(width, WelcomeSplashFooterComponent.Height);
        component.Layout(in props, width).Paint(
            buffer,
            new Rect(0, 0, width, WelcomeSplashFooterComponent.Height));

        string[] rows = TestRender.Art(buffer).Split('\n');
        await Assert.That(rows[0].Trim()).IsEqualTo(props.Banner);
        await Assert.That(rows[1].Trim()).IsEqualTo(props.ModelLine);
        await Assert.That(rows[2].Trim()).IsEqualTo("@file attach · !cmd shell · Ctrl+P settings");
        await Assert.That(rows[3].Trim()).IsEqualTo("/sessions switch · Ctrl+X commands · /undo rewind");
        int bannerX = (width - UnicodeWidth.Width(props.Banner.AsSpan())) / 2;
        await Assert.That(buffer.Get(bannerX, 0).Rune).IsEqualTo((int)'H');
        await Assert.That(buffer.Get(bannerX - 1, 0).Rune).IsEqualTo((int)' ');

        var compactProps = props with { Compact = true };
        var compactBuffer = TestRender.Buffer(width, WelcomeSplashFooterComponent.Height);
        component.Layout(in compactProps, width).Paint(
            compactBuffer,
            new Rect(0, 0, width, WelcomeSplashFooterComponent.Height));
        string[] compactRows = TestRender.Art(compactBuffer).Split('\n');
        await Assert.That(compactRows[2].Trim()).IsEqualTo("@file attach · !cmd shell · Ctrl+P settings");
        await Assert.That(compactRows[3].Trim()).IsEqualTo(string.Empty);
    }

    [Test]
    [NotInParallel("alloc-tripwire")]
    public async Task WelcomeSplashFooter_SteadyPaint_IsAllocationFree()
    {
        var component = new WelcomeSplashFooterComponent();
        var props = new WelcomeSplashFooterProps(
            Banner: "Harbor — modular AI coding agent [cellforge]",
            ModelLine: "model: mock/test",
            Compact: false);
        var buffer = TestRender.Buffer(60, WelcomeSplashFooterComponent.Height);
        var rect = new Rect(0, 0, 60, WelcomeSplashFooterComponent.Height);

        for (int i = 0; i < 16; i++)
        {
            component.Layout(in props, 60).Paint(buffer, rect);
        }

        await Assert.That(component.LayoutBuilds).IsEqualTo(1);

        GC.WaitForPendingFinalizers();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
        {
            component.Layout(in props, 60).Paint(buffer, rect);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        await Assert.That(allocated).IsEqualTo(0);
    }

    [Test]
    [NotInParallel]
    public async Task WelcomeSplashPanel_FooterPaintReusesLayout_UntilStaticPropsOrWidthChanges()
    {
        var panel = new WelcomeSplashPanel
        {
            Enabled = true,
            Pack = MascotPack.BuiltIn,
            Quips = MascotQuips.Disabled,
            Backdrop = WelcomeBackdropMode.Off,
            ColorModeOverride = MascotColorMode.TrueColor,
            WindowFocused = true,
            NowMs = 1000,
        };
        var buffer = TestRender.Buffer(140, 36);
        panel.Paint(buffer, new Rect(0, 0, 140, 36), empty: true);
        panel.Paint(buffer, new Rect(0, 0, 140, 36), empty: true);
        await Assert.That(panel.FooterLayoutBuildsForTests).IsEqualTo(1);

        panel.NowMs = 1100;
        panel.Paint(buffer, new Rect(0, 0, 140, 36), empty: true);
        await Assert.That(panel.FooterLayoutBuildsForTests).IsEqualTo(1);

        panel.ModelLine = "model: next";
        panel.Paint(buffer, new Rect(0, 0, 140, 36), empty: true);
        await Assert.That(panel.FooterLayoutBuildsForTests).IsEqualTo(2);
        panel.Paint(buffer, new Rect(0, 0, 140, 36), empty: true);
        await Assert.That(panel.FooterLayoutBuildsForTests).IsEqualTo(2);

        panel.Banner = "next banner";
        panel.Paint(buffer, new Rect(0, 0, 140, 36), empty: true);
        await Assert.That(panel.FooterLayoutBuildsForTests).IsEqualTo(3);

        var narrow = TestRender.Buffer(70, 18);
        panel.Paint(narrow, new Rect(0, 0, 70, 18), empty: true);
        await Assert.That(panel.FooterLayoutBuildsForTests).IsEqualTo(4);
        panel.Paint(narrow, new Rect(0, 0, 70, 18), empty: true);
        await Assert.That(panel.FooterLayoutBuildsForTests).IsEqualTo(4);
    }
}
