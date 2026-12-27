using System.Collections.Immutable;
using Harbor.Ui.App.Panels;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;

using Harbor.Ui.App.State;
using Harbor.Ui.Framework.State;
using Harbor.Ui.Framework.Panels;
namespace Harbor.Ui.App.Tests;

/// <summary>
///     Central hotkey dispatch contract: <see cref="ChatKeyMap" /> is the only
///     key→action table in the product. Shells (SpectreTui, RazorConsole,
///     Termina, TerminalGui) forward raw <see cref="UiKey" /> values and must not
///     duplicate these mappings — if a mapping moves back into a shell and out
///     of this table, these tests fail without launching any shell.
/// </summary>
public class ChatKeyMapTests
{
    private static readonly ChatKeyMap Map = new();

    [Test]
    public async Task Escape_ResolvesToQuit_FirstEntryWinsOverAbort()
    {
        await Assert.That(Map.Resolve(new UiKey(UiKeyCode.Escape))).IsEqualTo(ChatAction.Quit);
    }

    [Test]
    public async Task Enter_ResolvesToSubmit()
    {
        await Assert.That(Map.Resolve(new UiKey(UiKeyCode.Enter))).IsEqualTo(ChatAction.Submit);
    }

    [Test]
    public async Task NavigationKeys_ResolveToScrollActions()
    {
        await Assert.That(Map.Resolve(new UiKey(UiKeyCode.Up))).IsEqualTo(ChatAction.ScrollUpLine);
        await Assert.That(Map.Resolve(new UiKey(UiKeyCode.Down))).IsEqualTo(ChatAction.ScrollDownLine);
        await Assert.That(Map.Resolve(new UiKey(UiKeyCode.PageUp))).IsEqualTo(ChatAction.ScrollUpPage);
        await Assert.That(Map.Resolve(new UiKey(UiKeyCode.PageDown))).IsEqualTo(ChatAction.ScrollDownPage);
        await Assert.That(Map.Resolve(new UiKey(UiKeyCode.Home))).IsEqualTo(ChatAction.ScrollTop);
        await Assert.That(Map.Resolve(new UiKey(UiKeyCode.End))).IsEqualTo(ChatAction.ScrollBottom);
    }

    [Test]
    public async Task AltArrows_ResolveToInputHistory()
    {
        await Assert.That(Map.Resolve(new UiKey(UiKeyCode.Up, KeyModifierSet.Alt)))
            .IsEqualTo(ChatAction.InputHistoryPrev);
        await Assert.That(Map.Resolve(new UiKey(UiKeyCode.Down, KeyModifierSet.Alt)))
            .IsEqualTo(ChatAction.InputHistoryNext);
    }

    [Test]
    public async Task CtrlR_ResolvesToInputHistoryPrev()
    {
        await Assert.That(Map.Resolve(UiKey.ForChar('r', KeyModifierSet.Ctrl)))
            .IsEqualTo(ChatAction.InputHistoryPrev);
    }

    [Test]
    public async Task EditKeys_ResolveCorrectly()
    {
        await Assert.That(Map.Resolve(new UiKey(UiKeyCode.Tab))).IsEqualTo(ChatAction.Autocomplete);
        await Assert.That(Map.Resolve(new UiKey(UiKeyCode.Tab, KeyModifierSet.Ctrl)))
            .IsEqualTo(ChatAction.CyclePanelFocus);
        await Assert.That(Map.Resolve(new UiKey(UiKeyCode.Backspace))).IsEqualTo(ChatAction.Backspace);
        await Assert.That(Map.Resolve(new UiKey(UiKeyCode.F2))).IsEqualTo(ChatAction.ToggleFocus);
        await Assert.That(Map.Resolve(new UiKey(UiKeyCode.F12))).IsEqualTo(ChatAction.ToggleLogsPanel);
    }

    [Test]
    public async Task CtrlL_ResolvesToClear_InCoreTable()
    {
        await Assert.That(Map.Resolve(UiKey.ForChar('l', KeyModifierSet.Ctrl))).IsEqualTo(ChatAction.Clear);
    }

    [Test]
    public async Task CtrlC_ResolvesToAbort_InCoreTable()
    {
        await Assert.That(Map.Resolve(UiKey.ForChar('c', KeyModifierSet.Ctrl))).IsEqualTo(ChatAction.Abort);
    }

    [Test]
    public async Task Abort_HasNoEscapeBinding_EscapeAbortsViaQuitWhileBusy()
    {
        // #1112: Abort listed Escape after Quit, unreachable under first-match-wins
        // (Escape always resolved to Quit). Escape-during-a-run aborts via the
        // reducer's Quit-when-busy branch, so the Abort entry must stay Ctrl+C-only.
        var escapeOnAbort = false;
        foreach (var b in Map.Get(ChatAction.Abort).Bindings)
        {
            if (b.Code == UiKeyCode.Escape)
                escapeOnAbort = true;
        }
        await Assert.That(escapeOnAbort).IsFalse();
    }

    [Test]
    public async Task Quit_FoldOwnsTheBusySplit_TheQuitGestureHostReliesOnIt()
    {
        // #3619: the REPL quit gesture dispatches the resolved Quit action and
        // lets the reducer pick abort vs quit. Ctrl+C and Escape both reach this
        // fold, so the host no longer carries its own Agent.IsRunning() branch.
        var escape = new UiKey(UiKeyCode.Escape);
        var quit = Map.Resolve(escape);
        await Assert.That(quit).IsEqualTo(ChatAction.Quit);

        var idle = HarborChatReducer.Update(new HarborUiState(), new HarborAppMsg.KeyInput(quit, escape));
        await Assert.That(idle.Effect).IsTypeOf<HarborEffect.QuitApp>();

        var busy = HarborChatReducer.Update(
            new HarborUiState { Chat = new ChatDomainState { IsAgentRunning = true } },
            new HarborAppMsg.KeyInput(quit, escape));
        await Assert.That(busy.Effect).IsTypeOf<HarborEffect.AbortAgent>();
    }

    [Test]
    public async Task QuestionMark_ResolvesToHelpPanel_InCoreTable()
    {
        await Assert.That(Map.Resolve(UiKey.ForChar('?'))).IsEqualTo(ChatAction.HelpPanel);
    }

    [Test]
    public async Task CtrlJ_ResolvesToJumpPalette_InCoreTable()
    {
        await Assert.That(Map.Resolve(UiKey.ForChar('j', KeyModifierSet.Ctrl)))
            .IsEqualTo(ChatAction.JumpPalette);
    }

    [Test]
    public async Task GlobalChords_ResolveToTheirHostEffectActions()
    {
        // #3615: Ctrl+P/J/E and '/' used to be hand-decoded in the REPL. They
        // now live here, the single key→action table; the host runs the effect
        // (open a palette, hand the terminal to $EDITOR) outside the reducer.
        await Assert.That(Map.Resolve(UiKey.ForChar('p', KeyModifierSet.Ctrl)))
            .IsEqualTo(ChatAction.TogglePalette);
        await Assert.That(Map.Resolve(UiKey.ForChar('o', KeyModifierSet.Ctrl)))
            .IsEqualTo(ChatAction.TogglePalette);
        await Assert.That(Map.Resolve(UiKey.ForChar('j', KeyModifierSet.Ctrl)))
            .IsEqualTo(ChatAction.JumpPalette);
        await Assert.That(Map.Resolve(UiKey.ForChar('e', KeyModifierSet.Ctrl)))
            .IsEqualTo(ChatAction.OpenExternalEditor);
        await Assert.That(Map.Resolve(UiKey.ForChar('/')))
            .IsEqualTo(ChatAction.OpenSlashPalette);
    }

    [Test]
    public async Task GlobalChords_DoNotInterceptOtherChars()
    {
        // Only the declared chords claim a press. Plain letters and an
        // unclaimed Ctrl+char still reach the composer as ordinary Char.
        await Assert.That(Map.Resolve(UiKey.ForChar('p'))).IsEqualTo(ChatAction.Char);
        await Assert.That(Map.Resolve(UiKey.ForChar('e'))).IsEqualTo(ChatAction.Char);
        await Assert.That(Map.Resolve(UiKey.ForChar('x'))).IsEqualTo(ChatAction.Char);
        await Assert.That(Map.Resolve(UiKey.ForChar('/', KeyModifierSet.Ctrl))).IsEqualTo(ChatAction.Char);
    }

    [Test]
    public async Task CtrlAltK_ResolvesToWhichKey_BeforePanelSlot()
    {
        await Assert.That(Map.Resolve(UiKey.ForChar('k', KeyModifierSet.Ctrl | KeyModifierSet.Alt)))
            .IsEqualTo(ChatAction.WhichKey);
    }

    [Test]
    public async Task WhichKey_NeedsBothModifiers()
    {
        await Assert.That(Map.Resolve(UiKey.ForChar('k', KeyModifierSet.Ctrl))).IsNotEqualTo(ChatAction.WhichKey);
        await Assert.That(Map.Resolve(UiKey.ForChar('k', KeyModifierSet.Alt))).IsNotEqualTo(ChatAction.WhichKey);
        await Assert.That(Map.Resolve(UiKey.ForChar('k'))).IsEqualTo(ChatAction.Char);
    }

    [Test]
    public async Task WhichKey_TogglesRegisteredWhichKeyPanel()
    {
        var state = new HarborUiState
        {
            Ui = FrameworkUiState.Empty with {
                PanelOrder = ["whichkey"]
            },
            Workspace = HarborWorkspaceState.Empty with {
                PanelStates = ImmutableDictionary<string, TuiPanelState>.Empty.SetItem("whichkey", TuiPanelState.Hidden)
            }
        };
        var key = UiKey.ForChar('k', KeyModifierSet.Ctrl | KeyModifierSet.Alt);
        var action = Map.Resolve(key);
        var result = HarborChatReducer.Update(state, new HarborAppMsg.KeyInput(action, key));
        await Assert.That(result.State.Workspace.PanelStates["whichkey"]).IsEqualTo(TuiPanelState.Visible);
    }

    [Test]
    public async Task WhichKey_WithoutRegisteredPanel_IsNoop()
    {
        var state = new HarborUiState();
        var key = UiKey.ForChar('k', KeyModifierSet.Ctrl | KeyModifierSet.Alt);
        var action = Map.Resolve(key);
        var result = HarborChatReducer.Update(state, new HarborAppMsg.KeyInput(action, key));
        await Assert.That(result.State.Workspace.PanelStates.ContainsKey("whichkey")).IsFalse();
    }

    [Test]
    public async Task LineFeed_ResolvesToJumpPalette_TerminalAlias()
    {
        // Some terminals report Ctrl+J as a bare LF (0x0A) with no Ctrl flag.
        await Assert.That(Map.Resolve(new UiKey(UiKeyCode.Char, KeyModifierSet.None, '\n')))
            .IsEqualTo(ChatAction.JumpPalette);
        await Assert.That(Map.Resolve(new UiKey(UiKeyCode.Char, KeyModifierSet.Ctrl, '\n')))
            .IsEqualTo(ChatAction.JumpPalette);
    }

    [Test]
    public async Task PrintableChar_FallsThroughToChar()
    {
        await Assert.That(Map.Resolve(UiKey.ForChar('x'))).IsEqualTo(ChatAction.Char);
    }

    [Test]
    public async Task UnknownKey_ResolvesToNone()
    {
        await Assert.That(Map.Resolve(UiKey.Unknown)).IsEqualTo(ChatAction.None);
        await Assert.That(Map.Resolve(new UiKey(UiKeyCode.None))).IsEqualTo(ChatAction.None);
    }

    [Test]
    public async Task ShellHotkeys_HaveBindingsInCoreTable()
    {
        // Regression guard: Clear / Abort / HelpPanel / JumpPalette used to be
        // (partly) resolved by per-shell if/else branches. They must stay
        // resolvable from raw UiKey values through this table alone.
        foreach (ChatAction action in new[]
                 {
                     ChatAction.Clear, ChatAction.Abort, ChatAction.HelpPanel, ChatAction.JumpPalette
                 })
        {
            var entry = Map.Get(action);
            await Assert.That(entry.Bindings.Length).IsGreaterThan(0);
        }
    }

    [Test]
    public async Task JumpPalette_TogglesRegisteredJumpPanel()
    {
        var state = new HarborUiState
        {
            Ui = FrameworkUiState.Empty with {
                PanelOrder = ["jump"]
            },
            Workspace = HarborWorkspaceState.Empty with {
                PanelStates = ImmutableDictionary<string, TuiPanelState>.Empty.SetItem("jump", TuiPanelState.Hidden)
            }
        };
        var action = Map.Resolve(UiKey.ForChar('j', KeyModifierSet.Ctrl));
        var result = HarborChatReducer.Update(state, new HarborAppMsg.KeyInput(action, UiKey.ForChar('j', KeyModifierSet.Ctrl)));
        await Assert.That(result.State.Workspace.PanelStates["jump"]).IsEqualTo(TuiPanelState.Visible);
    }

    [Test]
    public async Task JumpPalette_WithoutRegisteredPanel_IsNoop()
    {
        var state = new HarborUiState();
        var action = Map.Resolve(new UiKey(UiKeyCode.Char, KeyModifierSet.None, '\n'));
        var result = HarborChatReducer.Update(state, new HarborAppMsg.KeyInput(action, new UiKey(UiKeyCode.Char, KeyModifierSet.None, '\n')));
        await Assert.That(result.State.Workspace.PanelStates.ContainsKey("jump")).IsFalse();
    }

    // ── tab strip (#389) ───────────────────────────────────────────────────
    // The tab actions live in the shared table, not in a shell: every renderer
    // that resolves through ChatKeyMap gets them for free.

    [Test]
    public async Task TabActions_HaveBindingsInCoreTable()
    {
        foreach (ChatAction action in new[]
                 {
                     ChatAction.NextTab, ChatAction.PreviousTab, ChatAction.CloseTab, ChatAction.OpenTab
                 })
        {
            var entry = Map.Get(action);
            await Assert.That(entry.Bindings.Length).IsGreaterThan(0);
            await Assert.That(entry.Label).IsNotEqualTo(string.Empty);
        }
    }

    [Test]
    public async Task CtrlW_ResolvesToCloseTab()
    {
        await Assert.That(Map.Resolve(UiKey.ForChar('w', KeyModifierSet.Ctrl))).IsEqualTo(ChatAction.CloseTab);
    }

    [Test]
    public async Task CtrlT_ResolvesToOpenTab()
    {
        await Assert.That(Map.Resolve(UiKey.ForChar('t', KeyModifierSet.Ctrl))).IsEqualTo(ChatAction.OpenTab);
    }

    [Test]
    public async Task CtrlTab_ResolvesToNextTab_WhenStripIsOpen()
    {
        await Assert.That(Map.Resolve(new UiKey(UiKeyCode.Tab, KeyModifierSet.Ctrl), WithTabs(2)))
            .IsEqualTo(ChatAction.NextTab);
    }

    [Test]
    public async Task CtrlShiftTab_ResolvesToPreviousTab_WhenStripIsOpen()
    {
        var key = new UiKey(UiKeyCode.Tab, KeyModifierSet.Ctrl | KeyModifierSet.Shift);
        await Assert.That(Map.Resolve(key, WithTabs(2))).IsEqualTo(ChatAction.PreviousTab);
    }

    [Test]
    public async Task CtrlTab_FallsBackToPanelCycle_WhenStripIsClosed()
    {
        // The chord is shared, so the guard is what keeps the pre-#389 meaning
        // intact: one tab (or none) is not a strip to cycle.
        await Assert.That(Map.Resolve(new UiKey(UiKeyCode.Tab, KeyModifierSet.Ctrl), WithTabs(1)))
            .IsEqualTo(ChatAction.CyclePanelFocus);
        await Assert.That(Map.Resolve(new UiKey(UiKeyCode.Tab, KeyModifierSet.Ctrl), new HarborUiState()))
            .IsEqualTo(ChatAction.CyclePanelFocus);
    }

    [Test]
    public async Task TabGuards_NeverFire_WithoutAStateSnapshot()
    {
        // Resolve(key) is the state-less overload every pre-#389 caller uses;
        // a guard that fired on null would silently steal Ctrl+Tab from panels.
        await Assert.That(Map.Resolve(new UiKey(UiKeyCode.Tab, KeyModifierSet.Ctrl)))
            .IsEqualTo(ChatAction.CyclePanelFocus);
        await Assert.That(Map.Resolve(new UiKey(UiKeyCode.Tab, KeyModifierSet.Ctrl | KeyModifierSet.Shift)))
            .IsEqualTo(ChatAction.CyclePanelFocus);
    }

    [Test]
    public async Task TabActions_DoNotStealPlainTabOrShiftTab()
    {
        var state = WithTabs(3);
        // Plain Tab is autocomplete and must stay that way while tabs are open.
        await Assert.That(Map.Resolve(new UiKey(UiKeyCode.Tab), state)).IsEqualTo(ChatAction.Autocomplete);
        // Shift+Tab matches neither the tab pair (no Ctrl) nor CyclePanelFocus,
        // so it stays unbound exactly as it was before #389.
        await Assert.That(Map.Resolve(new UiKey(UiKeyCode.Tab, KeyModifierSet.Shift), state))
            .IsEqualTo(ChatAction.None);
    }

    private static HarborUiState WithTabs(int count)
    {
        var tabs = Enumerable.Range(0, count)
            .Select(i => new SessionTab(Harbor.Abstractions.Models.Identifiers.SessionId.Create($"s{i}"), $"t{i}"))
            .ToImmutableArray();
        return new HarborUiState
        {
            Chat = new ChatDomainState
            {
                TabStrip = new TabStripState { Tabs = tabs, ActiveTabId = tabs[0].SessionId }
            }
        };
    }
}
