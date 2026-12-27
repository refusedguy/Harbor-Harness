using System.Collections.Immutable;
using Harbor.Ui.App.Panels;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;

using Harbor.Ui.App.State;
using Harbor.Ui.Framework.State;
using Harbor.Ui.Framework.Panels;
namespace Harbor.Ui.App.Tests;

/// <summary>
///     Acceptance tests for the GENERIC half of the TEA split (#33/T4, #364):
///     <see cref="HarborAppReducer" /> with no domain extension at all.
/// </summary>
/// <remarks>
///     <para>
///         This file deliberately references no Harbor domain type — no
///         <c>AgentEvent</c>, no <c>ChatLine</c>, no <c>ChatRole</c>. If any of
///         these tests ever needs one, the generic reducer has leaked domain
///         knowledge and the split has regressed.
///     </para>
///     <para>
///         Coverage: panels (toggle / focus / cycle / resize / seed / cursor /
///         directory), scroll (line / page / top / bottom / clamp / reset),
///         input editing (char / backspace / history / autocomplete /
///         newline), focus toggle, quit and reset — plus the busy gate injected
///         through a stub <see cref="IReducerPlugin{TState, TMsg, TEffect}" /> and the ordering
///         contract (extension claims → generic → extension folds).
///     </para>
/// </remarks>
public class AppReducerGenericTests
{
    private static HarborUiState WithPanels(params string[] ids) =>
        new()
        {
            Ui = FrameworkUiState.Empty with {
                PanelOrder = [.. ids]
            },
            Workspace = HarborWorkspaceState.Empty with {
                PanelStates = Enumerable.Range(0, ids.Length)
                    .ToImmutableDictionary(i => ids[i], _ => TuiPanelState.Hidden)
            }
        };

    private static HarborUiState Measured(int viewport, int total) =>
        new() { Ui = FrameworkUiState.Empty with { ViewportLines = viewport, TotalLines = total } };

    // ── panels ─────────────────────────────────────────────────────────────

    [Test]
    public async Task TogglePanel_FlipsHiddenToVisible()
    {
        var result = HarborAppReducer.Update(WithPanels("alpha"), new HarborAppMsg.TogglePanel("alpha"));
        await Assert.That(result.State.Workspace.PanelStates["alpha"]).IsEqualTo(TuiPanelState.Visible);
    }

    [Test]
    public async Task TogglePanel_UnknownId_IsNoOp()
    {
        var state = WithPanels("alpha");
        var result = HarborAppReducer.Update(state, new HarborAppMsg.TogglePanel("does-not-exist"));
        await Assert.That(result.State).IsSameReferenceAs(state);
    }

    [Test]
    public async Task TogglePanel_FocusedPanel_ClearsFocus()
    {
        var state = HarborAppReducer.FocusPanel(WithPanels("alpha"), "alpha");
        var result = HarborAppReducer.Update(state, new HarborAppMsg.TogglePanel("alpha"));
        await Assert.That(result.State.Ui.FocusedPanelId).IsNull();
    }

    [Test]
    public async Task FocusPanel_Null_DemotesPreviousFocus()
    {
        var focused = HarborAppReducer.FocusPanel(WithPanels("alpha"), "alpha");
        var result = HarborAppReducer.Update(focused, new HarborAppMsg.FocusPanel(null));
        await Assert.That(result.State.Ui.FocusedPanelId).IsNull();
        await Assert.That(result.State.Workspace.PanelStates["alpha"]).IsEqualTo(TuiPanelState.Visible);
    }

    [Test]
    public async Task TogglePanel_OpeningSecondPanel_ClosesThePreviousOne()
    {
        var state = WithPanels("a", "b");
        state = HarborAppReducer.Update(state, new HarborAppMsg.TogglePanel("a")).State;
        await Assert.That(state.Workspace.PanelStates["a"]).IsEqualTo(TuiPanelState.Visible);

        state = HarborAppReducer.Update(state, new HarborAppMsg.TogglePanel("b")).State;
        await Assert.That(state.Workspace.PanelStates["a"]).IsEqualTo(TuiPanelState.Hidden);
        await Assert.That(state.Workspace.PanelStates["b"]).IsEqualTo(TuiPanelState.Visible);
        await Assert.That(state.Ui.FocusedPanelId).IsNull();

        // Closing the only active panel leaves nothing open.
        state = HarborAppReducer.Update(state, new HarborAppMsg.TogglePanel("b")).State;
        await Assert.That(state.Workspace.PanelStates["b"]).IsEqualTo(TuiPanelState.Hidden);
    }

    [Test]
    public async Task FocusPanel_ClosesBackgroundVisiblePanels()
    {
        var state = WithPanels("a", "b");
        state = state with
        {
            Workspace = state.Workspace with
            {
                PanelStates = state.Workspace.PanelStates
                    .SetItem("a", TuiPanelState.Visible)
                    .SetItem("b", TuiPanelState.Visible),
            }
        };

        state = HarborAppReducer.Update(state, new HarborAppMsg.FocusPanel("b")).State;
        await Assert.That(state.Workspace.PanelStates["a"]).IsEqualTo(TuiPanelState.Hidden);
        await Assert.That(state.Workspace.PanelStates["b"]).IsEqualTo(TuiPanelState.Focused);
        await Assert.That(state.Ui.FocusedPanelId).IsEqualTo("b");

        // Releasing focus keeps the active panel painted, not background.
        state = HarborAppReducer.Update(state, new HarborAppMsg.FocusPanel(null)).State;
        await Assert.That(state.Workspace.PanelStates["b"]).IsEqualTo(TuiPanelState.Visible);
        await Assert.That(state.Ui.FocusedPanelId).IsNull();
    }

    [Test]
    public async Task CyclePanelFocus_SingleActivePanel_ThenReturnsToChat()
    {
        var state = WithPanels("a", "b");
        state = HarborAppReducer.Update(state, new HarborAppMsg.TogglePanel("a")).State;
        state = HarborAppReducer.Update(state, new HarborAppMsg.TogglePanel("b")).State;
        await Assert.That(state.Workspace.PanelStates["a"]).IsEqualTo(TuiPanelState.Hidden);
        await Assert.That(state.Workspace.PanelStates["b"]).IsEqualTo(TuiPanelState.Visible);

        var first = HarborAppReducer.Update(state, new HarborAppMsg.CyclePanelFocus());
        await Assert.That(first.State.Ui.FocusedPanelId).IsEqualTo("b");

        var second = HarborAppReducer.Update(first.State, new HarborAppMsg.CyclePanelFocus());
        await Assert.That(second.State.Ui.FocusedPanelId).IsNull();
        await Assert.That(second.State.Workspace.PanelStates["b"]).IsEqualTo(TuiPanelState.Visible);
    }

    [Test]
    public async Task SeedPanels_DropsStaleFocusedIdWhenFocusedPanelIsOmitted()
    {
        var state = WithPanels("a", "b");
        state = HarborAppReducer.Update(state, new HarborAppMsg.FocusPanel("a")).State;
        await Assert.That(state.Ui.FocusedPanelId).IsEqualTo("a");

        state = HarborAppReducer.Update(state, new HarborAppMsg.SeedPanels(
            ImmutableArray.Create("b"),
            ImmutableDictionary<string, TuiPanelState>.Empty.SetItem("b", TuiPanelState.Hidden),
            ImmutableDictionary<string, int>.Empty.SetItem("b", 10))).State;
        await Assert.That(state.Ui.FocusedPanelId).IsNull();
        await Assert.That(state.Workspace.PanelStates.ContainsKey("a")).IsFalse();
    }

    [Test]
    public async Task ResizePanel_ClampsToRegistryBounds()
    {
        var state = WithPanels("a");
        // Unseeded panel: current size is 0, so +5 lands on 5 (inside the clamp).
        var grown = HarborAppReducer.Update(state, new HarborAppMsg.ResizePanel("a", 5));
        await Assert.That(grown.State.Ui.PanelSizes["a"]).IsEqualTo(5);

        var maxed = HarborAppReducer.Update(state, new HarborAppMsg.ResizePanel("a", 10_000));
        await Assert.That(maxed.State.Ui.PanelSizes["a"]).IsEqualTo(PanelRegistry.MaxSize);

        var mined = HarborAppReducer.Update(state, new HarborAppMsg.ResizePanel("a", -10_000));
        await Assert.That(mined.State.Ui.PanelSizes["a"]).IsEqualTo(PanelRegistry.MinSize);

        // Seeding a size first makes the delta relative to it.
        var seeded = HarborAppReducer.Update(state, new HarborAppMsg.ResizePanel("a", 20));
        var bigger = HarborAppReducer.Update(seeded.State, new HarborAppMsg.ResizePanel("a", 5));
        await Assert.That(bigger.State.Ui.PanelSizes["a"]).IsEqualTo(25);
    }

    [Test]
    public async Task SeedPanels_ReplacesRegistrySnapshot()
    {
        var result = HarborAppReducer.Update(new HarborUiState(), new HarborAppMsg.SeedPanels(
            ["x", "y"],
            ImmutableDictionary<string, TuiPanelState>.Empty.SetItem("x", TuiPanelState.Visible),
            ImmutableDictionary<string, int>.Empty.SetItem("x", 12)));
        await Assert.That(result.State.Ui.PanelOrder).IsEquivalentTo(new[] { "x", "y" });
        await Assert.That(result.State.Workspace.PanelStates["x"]).IsEqualTo(TuiPanelState.Visible);
        await Assert.That(result.State.Ui.PanelSizes["x"]).IsEqualTo(12);
    }

    [Test]
    public async Task SetPanelCursor_ClampsNegativeToZero()
    {
        var result = HarborAppReducer.Update(new HarborUiState(), new HarborAppMsg.SetPanelCursor("diag", -3));
        await Assert.That(result.State.Workspace.PanelCursors["diag"]).IsEqualTo(0);
    }

    [Test]
    public async Task SetPanelDirectory_ResetsCursorAtomically()
    {
        var state = HarborAppReducer.Update(new HarborUiState(), new HarborAppMsg.SetPanelCursor("tree", 4)).State;
        var result = HarborAppReducer.Update(state, new HarborAppMsg.SetPanelDirectory("tree", "/tmp"));
        await Assert.That(result.State.Workspace.PanelDirs["tree"]).IsEqualTo("/tmp");
        await Assert.That(result.State.Workspace.PanelCursors["tree"]).IsEqualTo(0);
    }

    // ── scroll ─────────────────────────────────────────────────────────────

    [Test]
    public async Task KeyInput_ScrollUpLine_IncrementsOffsetWithinBounds()
    {
        var state = Measured(10, 100);
        var result = HarborAppReducer.Update(state,
            new HarborAppMsg.KeyInput(ChatAction.ScrollUpLine, new UiKey(UiKeyCode.Up)));
        await Assert.That(result.State.Ui.ScrollOffset).IsEqualTo(1);
    }

    [Test]
    public async Task KeyInput_ScrollTop_ClampsToMaxScroll()
    {
        var state = Measured(10, 100);
        var result = HarborAppReducer.Update(state,
            new HarborAppMsg.KeyInput(ChatAction.ScrollTop, new UiKey(UiKeyCode.Home)));
        await Assert.That(result.State.Ui.ScrollOffset).IsEqualTo(90);
    }

    [Test]
    public async Task KeyInput_ScrollBottom_PinsToTail()
    {
        var state = new HarborUiState { Ui = FrameworkUiState.Empty with { ViewportLines = 10, TotalLines = 100, ScrollOffset = 40 } };
        var result = HarborAppReducer.Update(state,
            new HarborAppMsg.KeyInput(ChatAction.ScrollBottom, new UiKey(UiKeyCode.End)));
        await Assert.That(result.State.Ui.ScrollOffset).IsEqualTo(0);
    }

    [Test]
    public async Task ScrollClamp_ClampsToReportedMaximum()
    {
        var state = new HarborUiState { Ui = FrameworkUiState.Empty with { ViewportLines = 10, TotalLines = 100, ScrollOffset = 80 } };
        var result = HarborAppReducer.Update(state, new HarborAppMsg.ScrollClamp(20));
        await Assert.That(result.State.Ui.ScrollOffset).IsEqualTo(20);
    }

    [Test]
    public async Task ScrollClamp_NegativeMaximum_ClampsToZero()
    {
        var state = new HarborUiState { Ui = FrameworkUiState.Empty with { ViewportLines = 10, TotalLines = 100, ScrollOffset = 5 } };
        var result = HarborAppReducer.Update(state, new HarborAppMsg.ScrollClamp(-1));
        await Assert.That(result.State.Ui.ScrollOffset).IsEqualTo(0);
    }

    [Test]
    public async Task ScrollResetToTail_PinsOffsetToZero()
    {
        var state = new HarborUiState { Ui = FrameworkUiState.Empty with { ScrollOffset = 30 } };
        var result = HarborAppReducer.Update(state, new HarborAppMsg.ScrollResetToTail());
        await Assert.That(result.State.Ui.ScrollOffset).IsEqualTo(0);
    }

    [Test]
    public async Task ScrollPercent_IsDerivedFromTheGenericPart()
    {
        var state = new HarborUiState { Ui = FrameworkUiState.Empty with { ViewportLines = 10, TotalLines = 110, ScrollOffset = 50 } };
        await Assert.That(state.Ui.ScrollPercent).IsEqualTo(50);
    }

    // ── focus / input ──────────────────────────────────────────────────────

    [Test]
    public async Task KeyInput_ToggleFocus_FlipsFocusMode()
    {
        var result = HarborAppReducer.Update(new HarborUiState(),
            new HarborAppMsg.KeyInput(ChatAction.ToggleFocus, new UiKey(UiKeyCode.Tab)));
        await Assert.That(result.State.Workspace.Focus).IsEqualTo(FocusMode.Chat);
    }

    [Test]
    public async Task KeyInput_Char_AppendsToInputBox()
    {
        var result = HarborAppReducer.Update(new HarborUiState(),
            new HarborAppMsg.KeyInput(ChatAction.Char, UiKey.ForChar('h')));
        await Assert.That(result.State.Workspace.Input.Text).IsEqualTo("h");
    }

    [Test]
    public async Task KeyInput_Char_IgnoredWhenPanelOwnsFocus()
    {
        var state = new HarborUiState { Ui = FrameworkUiState.Empty,
        Workspace = HarborWorkspaceState.Empty with { Focus = FocusMode.Chat } };
        var result = HarborAppReducer.Update(state,
            new HarborAppMsg.KeyInput(ChatAction.Char, UiKey.ForChar('h')));
        await Assert.That(result.State.Workspace.Input.Text).IsEmpty();
    }

    [Test]
    public async Task KeyInput_Backspace_RemovesLastChar()
    {
        var state = new HarborUiState { Ui = FrameworkUiState.Empty,
        Workspace = HarborWorkspaceState.Empty with { Input = new InputModel("abc", [], -1) } };
        var result = HarborAppReducer.Update(state,
            new HarborAppMsg.KeyInput(ChatAction.Backspace, new UiKey(UiKeyCode.Backspace)));
        await Assert.That(result.State.Workspace.Input.Text).IsEqualTo("ab");
    }

    [Test]
    public async Task InputText_ReplacesInputBoxContent()
    {
        var result = HarborAppReducer.Update(new HarborUiState(), new HarborAppMsg.InputText("/models"));
        await Assert.That(result.State.Workspace.Input.Text).IsEqualTo("/models");
    }

    [Test]
    public async Task KeyInput_InsertNewline_AppendsNewline()
    {
        var result = HarborAppReducer.Update(new HarborUiState(),
            new HarborAppMsg.KeyInput(ChatAction.InsertNewline, new UiKey(UiKeyCode.Enter)));
        await Assert.That(result.State.Workspace.Input.Text).IsEqualTo("\n");
    }

    [Test]
    public async Task KeyInput_InsertNewline_CtrlEnterIsDropped()
    {
        var result = HarborAppReducer.Update(new HarborUiState(),
            new HarborAppMsg.KeyInput(ChatAction.InsertNewline,
                new UiKey(UiKeyCode.Enter, KeyModifierSet.Ctrl)));
        await Assert.That(result.State.Workspace.Input.Text).IsEmpty();
    }

    [Test]
    public async Task KeyInput_Autocomplete_OnlyForSlashPrefix()
    {
        var typed = HarborAppReducer.Update(new HarborUiState(),
            new HarborAppMsg.KeyInput(ChatAction.Char, UiKey.ForChar('/'))).State;
        var result = HarborAppReducer.Update(typed,
            new HarborAppMsg.KeyInput(ChatAction.Autocomplete, new UiKey(UiKeyCode.Tab)));
        await Assert.That(result.State.Workspace.Input.Text).StartsWith("/");
    }

    // ── lifecycle ──────────────────────────────────────────────────────────

    [Test]
    public async Task Quit_SetsShouldQuitFlag()
    {
        var result = HarborAppReducer.Update(new HarborUiState(), new HarborAppMsg.Quit());
        await Assert.That(result.State.Ui.ShouldQuit).IsTrue();
    }

    [Test]
    public async Task Reset_ReturnsFreshState()
    {
        var dirty = HarborAppReducer.Update(WithPanels("a"), new HarborAppMsg.Quit()).State;
        var result = HarborAppReducer.Update(dirty, new HarborAppMsg.Reset());
        await Assert.That(result.State).IsEqualTo(new HarborUiState());
    }

    [Test]
    public async Task ViewportAndHistoryMeasured_UpdateGeometry()
    {
        var state = HarborAppReducer.Update(new HarborUiState(), new HarborAppMsg.Viewport(24)).State;
        state = HarborAppReducer.Update(state, new HarborAppMsg.HistoryMeasured(240)).State;
        await Assert.That(state.Ui.ViewportLines).IsEqualTo(24);
        await Assert.That(state.Ui.TotalLines).IsEqualTo(240);
    }

    // ── the extension contract ─────────────────────────────────────────────

    [Test]
    public async Task BusyExtension_SuppressesEditingButKeepsScroll()
    {
        var state = new HarborUiState { Ui = FrameworkUiState.Empty with { ViewportLines = 10, TotalLines = 100, ScrollOffset = 3 } };

        var typed = HarborAppReducer.Update(state,
            new HarborAppMsg.KeyInput(ChatAction.Char, UiKey.ForChar('x')), BusyPlugin.Instance);
        await Assert.That(typed.State.Workspace.Input.Text).IsEmpty();

        var scrolled = HarborAppReducer.Update(state,
            new HarborAppMsg.KeyInput(ChatAction.ScrollUpLine, new UiKey(UiKeyCode.Up)), BusyPlugin.Instance);
        await Assert.That(scrolled.State.Ui.ScrollOffset).IsEqualTo(4);
    }

    [Test]
    public async Task Extension_ClaimsMessageBeforeGenericArms()
    {
        var result = HarborAppReducer.Update(new HarborUiState(), new HarborAppMsg.Quit(), BusyPlugin.Instance);
        await Assert.That(result.Effect).IsTypeOf<HarborEffect.QuitApp>();
    }

    [Test]
    public async Task Extension_AfterHook_FoldsOnTopOfGenericTransition()
    {
        var result = HarborAppReducer.Update(
            new HarborUiState { Ui = FrameworkUiState.Empty with { ScrollOffset = 12 } },
            new HarborAppMsg.ScrollResetToTail(),
            BusyPlugin.Instance);
        await Assert.That(result.State.Ui.ScrollOffset).IsEqualTo(0);
        await Assert.That(result.State.Chat.Status).IsEqualTo("folded-by-extension");
    }

    /// <summary>
    ///     Minimal stateless plugin: claims <see cref="HarborAppMsg.Quit" /> with its own
    ///     effect, reports busy, and folds a marker status on every transition.
    ///     Proves the generic reducer is reachable/extendable without a fork.
    /// </summary>
    private sealed class BusyPlugin : IReducerPlugin<HarborUiState, HarborAppMsg, HarborEffect>
    {
        public static readonly BusyPlugin Instance = new();

        public ReduceResult<HarborUiState, HarborEffect>? Reduce(HarborUiState state, HarborAppMsg msg) => msg switch
        {
            HarborAppMsg.Quit => new ReduceResult<HarborUiState, HarborEffect>(state, new HarborEffect.QuitApp()),
            _ => null
        };

        public bool IsBusy(HarborUiState state) => true;

        public HarborUiState After(HarborUiState state, HarborAppMsg msg) =>
            state with { Chat = state.Chat with { Status = "folded-by-extension" } };
    }
}
