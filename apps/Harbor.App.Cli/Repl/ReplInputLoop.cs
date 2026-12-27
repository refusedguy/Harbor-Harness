using System.Linq;
using Harbor.Abstractions.Agents;
using Harbor.App.Cli.Repl.Commands;
using Harbor.Ui.App.Commands;
using Harbor.Tui.CellForge.Capabilities;
using Harbor.Tui.CellForge.Input;
using Harbor.Tui.CellForge.Mascot;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Ui.Framework.Rendering;
using Harbor.Ui.Framework.Rendering.Input;
using Harbor.Tui.CellForge.Widgets;
using Microsoft.Extensions.Logging;
// #436: same shared-name pins as Harbor.Tui.CellForge/GlobalUsings.cs — the
// Rendering vocabulary keeps its historical meaning in this file; engine-typed
// sites qualify through EngineCells.
using KeyContext = Harbor.Tui.CellForge.Input.KeyContext;
using CellStyle = Harbor.Ui.Framework.Rendering.CellStyle;
using PackedColor = Harbor.Ui.Framework.Rendering.PackedColor;
using StyleAttr = Harbor.Ui.Framework.Rendering.StyleAttr;
using UnicodeWidth = Harbor.Ui.Framework.Rendering.UnicodeWidth;
using KeyEvent = Harbor.Ui.Framework.Rendering.Input.KeyEvent;
using KeyCode = Harbor.Ui.Framework.Rendering.Input.KeyCode;
using KeyModifiers = Harbor.Ui.Framework.Rendering.Input.KeyModifiers;
using KeyEventType = Harbor.Ui.Framework.Rendering.Input.KeyEventType;
using IFocusTarget = Harbor.Ui.Framework.Rendering.Input.IFocusTarget;
using UiKeyDto = Harbor.Ui.Framework.Rendering.Input.UiKeyDto;
using UiKeyKind = Harbor.Ui.Framework.Rendering.Input.UiKeyKind;
using UiKeyMods = Harbor.Ui.Framework.Rendering.Input.UiKeyMods;
using EngineCells = Harbor.Tui.CellForge.Rendering;
using EngineInput = Harbor.Tui.CellForge.Input;

using Harbor.Ui.App.State;
using Harbor.Ui.Framework.State;
namespace Harbor.App.Cli.Repl;

/// <summary>
///     Key and paste routing behind the CellForge REPL (G2 split of
///     <see cref="CellForgeReplRunner"/>, issue #174): composer key resolution
///     and the idle double-Ctrl+C quit gesture. Prompt history is owned by
///     <see cref="SessionPromptHistory"/> and the quit gesture window by
///     <see cref="AbortGestureTracker"/>. Mouse input is forwarded to
///     <see cref="ReplClickRouter"/>. Stateless service — all mutable state
///     stays on the runner's collaborators and is reached through internal
///     accessors, so the split moves code without moving behavior.
/// </summary>
internal sealed class ReplInputLoop(CellForgeReplRunner host)
{
    /// <summary>
    ///     Title of the <c>/jump</c> palette frame (#857). A literal rather
    ///     than <c>new JumpCommand().Title</c>: this loop is a singleton per
    ///     runner, so building a command to read a display string would allocate
    ///     per keystroke for no gain, and the catalog still owns the value.
    /// </summary>
    private const string JumpCommandTitle = "Jump";

    /// <summary>
    ///     #3617: the modal barriers as named key contexts. One instance per
    ///     loop; bindings are set once in the constructor and the contexts are
    ///     read-only from here on (rebind is a test/diagnostic concern).
    /// </summary>
    private readonly ReplModalKeyContexts _keyContexts = new();

    private async Task<bool> TryHandleShellSidebarKeyAsync(KeyEvent key, CancellationToken ct)
    {
        if (!host.Screen.Shell.SupportsShell || key.EventType != KeyEventType.Press)
        {
            return false;
        }

        bool sidebarFocused = host.Shell.SidebarFocused || host.Shell.SearchFocused;
        if (!sidebarFocused)
        {
            if (key.Key == KeyCode.Tab
                && key.Modifiers == KeyModifiers.None
                && host._composer.Buffer.IsEmpty
                && !host.Panels.ShellPanelFocused)
            {
                if (host.Screen.ShellSidebar is { IsVisible: true } side && side.Rect.Width > 0)
                {
                    host.Shell.FocusSidebar();
                    return true;
                }

                if (host.Panels.TryFocusShellPanel())
                {
                    return true;
                }
            }

            return false;
        }

        if (host.Shell.SearchFocused)
        {
            switch (key.Key)
            {
                case KeyCode.Escape:
                    host.Shell.ExitFocus();
                    return true;
                case KeyCode.Backspace:
                    host.Shell.SearchBackspace();
                    return true;
                case KeyCode.Enter:
                    _ = await host.Shell.ActivateSelectionAsync(ct).ConfigureAwait(false);
                    return true;
                case KeyCode.Up:
                    host.Shell.MoveSelection(-1);
                    return true;
                case KeyCode.Down:
                    host.Shell.MoveSelection(1);
                    return true;
                case KeyCode.Char when key.Modifiers.AcceptsTypedChar():
                    host.Shell.SearchAppend((char)key.Character.Value);
                    return true;
                default:
                    return !key.Modifiers.IsCommandModifier();
            }
        }

        if (host.Shell.IsSessionRenaming)
        {
            switch (key.Key)
            {
                case KeyCode.Escape:
                    host.Shell.CancelSessionInteraction();
                    return true;
                case KeyCode.Enter:
                    await host.Shell.CommitSessionRenameAsync(ct).ConfigureAwait(false);
                    return true;
                case KeyCode.Backspace:
                    host.Shell.RenameBackspace();
                    return true;
                case KeyCode.Char when key.Modifiers.AcceptsTypedChar():
                    host.Shell.RenameAppend((char)key.Character.Value);
                    return true;
                default:
                    return !key.Modifiers.IsCommandModifier();
            }
        }

        switch (key.Key)
        {
            case KeyCode.Escape:
                if (host.Shell.HasArmedSessionDelete)
                {
                    host.Shell.CancelSessionInteraction();
                }
                else
                {
                    host.Shell.ExitFocus();
                }

                return true;
            case KeyCode.Up:
                host.Shell.MoveSelection(-1);
                return true;
            case KeyCode.Down:
                host.Shell.MoveSelection(1);
                return true;
            case KeyCode.Enter:
                _ = await host.Shell.ActivateSelectionAsync(ct).ConfigureAwait(false);
                return true;
            case KeyCode.Tab:
                if (host.Panels.TryFocusShellPanel())
                {
                    return true;
                }

                host.Shell.ExitFocus();
                return true;
            case KeyCode.Backspace:
                return false;
            case KeyCode.Char when key.Modifiers.AcceptsTypedChar() && key.Character.Value == ' ':
                return true;
            case KeyCode.Char when key.Modifiers.AcceptsTypedChar() && key.Character.Value == '/':
                host.Shell.BeginSearch();
                return true;
            case KeyCode.Char when key.Modifiers.AcceptsTypedChar()
                && (key.Character.Value is 'p' or 'P') && host.Shell.HasSessionSelection:
                host.Shell.ToggleSessionPin();
                return true;
            case KeyCode.Char when key.Modifiers.AcceptsTypedChar()
                && (key.Character.Value is 'r' or 'R') && host.Shell.HasSessionSelection:
                host.Shell.BeginSessionRename();
                return true;
            case KeyCode.Char when key.Modifiers.AcceptsTypedChar()
                && (key.Character.Value is 'd' or 'D') && host.Shell.HasSessionSelection:
                await host.Shell.HandleSessionDeleteAsync(ct).ConfigureAwait(false);
                return true;
            case KeyCode.Char when key.Modifiers.AcceptsTypedChar():
                host.Shell.BeginSearch();
                host.Shell.SearchAppend((char)key.Character.Value);
                return true;
            default:
                return !key.Modifiers.IsCommandModifier();
        }
    }

    internal async Task HandleInputAsync(InputEvent evt, CancellationToken ct)
    {
        // Any user input can mutate composer, palette, scroll or selection —
        // the next frame takes the conservative full-scan path.
        host._replStore.DamageAll();
        // #3111: a session switch is observed on the next input event. Refill
        // the composer rail first, so the Up/Down in this very event walks the
        // prompts of the session it now belongs to (never the previous one).
        host.PromptHistory.Sync(host.SessionModel.Id);
        switch (evt.Kind)
        {
            case InputEventKind.Key:
                await HandleKeyAsync(ToRenderingKey(evt.Key), ct).ConfigureAwait(false);
                break;

            case InputEventKind.Capability when evt.Capability.Kind == CapabilityEventKind.Osc11BackgroundReport:
                host.Theme.ApplyAutoTheme(evt.Capability);
                break;

            case InputEventKind.Capability when evt.Capability.Kind == CapabilityEventKind.Osc99NotifyReport:
                host.Pipeline.NotifyHint = DesktopNotifyKind.Osc99;
                break;

            case InputEventKind.Focus:
                // #2218: CSI I / CSI O. The next ArmSpinner in the frame loop
                // reads this and parks the heartbeat while the window is blurred.
                // A focus report wakes the loop, so re-arming needs no extra
                // signal. This adds no plugin or extension axis.
                host._windowFocused = evt.Focus.IsFocused;
                break;

            case InputEventKind.Paste:
            {
                if (host.Overlays.ProviderAuth.Visible)
                {
                    _ = host.Overlays.ProviderAuth.HandlePaste(evt.Paste.Text);
                    host._replStore.DamageAll();
                    host._wake.Writer.TryWrite(null);
                    break;
                }

                // Paste payload is verbatim by parser contract — sanitize it
                // BEFORE it reaches the composer and, through submit, the agent
                // (osc-sprint): escape sequences and control bytes stripped, a
                // sanitized preview lands in the timeline. No new permissions —
                // after sanitization the paste is trusted input.
                PasteSanitizeResult sanitized = PasteSanitizer.Sanitize(evt.Paste.Text);
                if (sanitized.Modified)
                {
                    host.Bridge.AppendSystemLine(
                        $"⎘ paste: снято {sanitized.EscapeSequences} escape-последоват., {sanitized.ControlChars} control-символов");
                }
                else if (evt.Paste.Text.Contains('\n'))
                {
                    int lines = evt.Paste.Text.Count('\n') + 1;
                    host.Bridge.AppendSystemLine($"⎘ paste: {lines} строк — вставлено как текст, Enter не исполняется");
                }

                // The sanitized buffer IS the preview — the composer shows the
                // cleaned text; submit routes exactly what the user sees.
                // Store mirror (epic C): the TEA input box tracks the same
                // draft the composer paints (cf. CellForgeTuiRenderer sync).
                _ = host._composer.Buffer.InsertText(sanitized.Text);
                _ = host._replStore.Dispatch(new HarborAppMsg.InputText(host._composer.Buffer.SnapshotText()));
                break;
            }

            case InputEventKind.Resize:
                // Policy lives in ScreenSession: shrink ⇒ erase-in-display next frame.
                // Geometry (Viewport/HistoryMeasured/ScrollClamp) flows into the
                // TEA store on the next RenderFrameAsync (changed-only) — the
                // layout the clamp depends on settles only inside PrepareFrame.
                int resizeW = Math.Max(1, evt.Resize.Width);
                host.ScreenSession.Resize(resizeW, Math.Max(1, evt.Resize.Height));
                host.Shell.ApplySidebarResizePolicy(resizeW);
                break;

            case InputEventKind.Mouse:
                await host.ClickRouter.HandleMouseAsync(evt.Mouse, ct).ConfigureAwait(false);
                break;
        }
    }

    /// <summary>
    /// Engine-to-renderer key adapter (#436: the byte parser lives in the
    /// standalone leaf and produces engine keys; every consumer behind this
    /// loop — palette, vim, composer, mapper — speaks the Rendering
    /// vocabulary). Exact field-for-field copy; both structs are the same
    /// shape by construction (verbatim port), so no meaning is lost.
    /// Per-keystroke cost, never per-frame.
    /// </summary>
    private static KeyEvent ToRenderingKey(in Harbor.Tui.CellForge.Input.KeyEvent key) => new(
        (KeyCode)(int)key.Key,
        key.Character,
        (KeyModifiers)(int)key.Modifiers,
        (KeyEventType)(int)key.EventType,
        key.IsKittyEncoded,
        key.Codepoint);

    /// <summary>
    /// Renderer-to-engine key adapter for #1620's adapted floating-terminal
    /// slice: that session now lives in the standalone engine and speaks the
    /// engine key vocabulary. Exact field-for-field copy, inverse of
    /// <see cref="ToRenderingKey"/>. Per-keystroke cost, never per-frame.
    /// </summary>
    private static Harbor.Tui.CellForge.Input.KeyEvent ToEngineKey(in KeyEvent key) => new(
        (Harbor.Tui.CellForge.Input.KeyCode)(int)key.Key,
        key.Character,
        (Harbor.Tui.CellForge.Input.KeyModifiers)(int)key.Modifiers,
        (Harbor.Tui.CellForge.Input.KeyEventType)(int)key.EventType,
        key.IsKittyEncoded,
        key.Codepoint);

    /// <summary>
    ///     Ghostty-safe tab shortcuts: Alt+1..9 and Alt+Left/Right reach the app
    ///     even when the terminal captures Ctrl+Tab / Ctrl+W / Ctrl+1..9. They
    ///     win only while a multi-tab strip is open; Alt+Shift+Left/Right stays
    ///     on the keymap's tab reorder.
    /// </summary>
    internal static HarborAppMsg? MapTabShortcut(KeyEvent key, TabStripState strip)
    {
        if (strip.Tabs.Length < 2
            || key.EventType != KeyEventType.Press
            || key.Modifiers != KeyModifiers.Alt)
        {
            return null;
        }

        int codepoint = key.Character.Value;
        if (key.Key == KeyCode.Char && codepoint >= '1' && codepoint <= '9')
        {
            return new HarborAppMsg.ActivateTabSlot(codepoint - '0');
        }

        if (key.Key == KeyCode.Left)
        {
            return new HarborAppMsg.CyclePreviousTab();
        }

        if (key.Key == KeyCode.Right)
        {
            return new HarborAppMsg.CycleNextTab();
        }

        return null;
    }

    private static bool IsSettingsChord(in KeyEvent key) =>
        key.EventType == KeyEventType.Press
        && key.Key == KeyCode.Char
        && key.Character.Value == ','
        && (key.Modifiers & KeyModifiers.Ctrl) != 0
        && (key.Modifiers & (KeyModifiers.Alt | KeyModifiers.Meta)) == 0;

    private static bool IsModelChord(in KeyEvent key) =>
        key.EventType == KeyEventType.Press
        && key.Key == KeyCode.Char
        && key.Character.Value == 'm'
        && (key.Modifiers & KeyModifiers.Ctrl) != 0
        && (key.Modifiers & (KeyModifiers.Alt | KeyModifiers.Meta)) == 0;

    internal async Task HandleKeyAsync(KeyEvent key, CancellationToken ct)
    {
        // Key routing can mutate gates, palette, vim state or the composer —
        // the next frame takes the conservative full-scan path.
        host._replStore.DamageAll();

        if (host.Tabs.ContextMenu.Visible)
        {
            TabContextAction? tabAction = host.Tabs.ContextMenu.HandleKey(key);
            if (tabAction is { } chosen)
            {
                host.Tabs.ExecuteContextAction(chosen);
            }
            else
            {
                host._wake.Writer.TryWrite(null);
            }

            return;
        }

        if (host.Overlays.ModelPicker.Visible)
        {
            if (host.Overlays.ModelPicker.Overlay.HandleKey(key))
            {
                host._wake.Writer.TryWrite(null);
            }

            return;
        }

        if (host.Overlays.ProviderAuth.Visible)
        {
            await host.Overlays.ProviderAuth.HandleKeyAsync(key, ct).ConfigureAwait(false);
            return;
        }

        if (IsSettingsChord(key))
        {
            host.SettingsFlow.ToggleSettings();
            return;
        }

        if (IsModelChord(key) && !host.SettingsFlow.Window.Visible)
        {
            await host.Overlays.ModelPicker.OpenAsync(ct).ConfigureAwait(false);
            return;
        }

        if (host.Overlays.SessionPicker.Visible)
        {
            host.Overlays.SessionPicker.Overlay.State.AgentBusy = host.Agent.IsRunning();
            if (host.Overlays.SessionPicker.Overlay.HandleKey(key))
            {
                host._wake.Writer.TryWrite(null);
            }

            return;
        }

        if (host.Overlays.ContextBreakdown.Visible)
        {
            if (host.Overlays.ContextBreakdown.Overlay.HandleKey(key))
            {
                host._wake.Writer.TryWrite(null);
            }

            return;
        }

        if (host.Overlays.FilePicker.Visible)
        {
            _ = host.Overlays.FilePicker.Picker.HandleKey(key);
            host._wake.Writer.TryWrite(null);
            return;
        }

        if (host.Overlays.QueuedDock.IsOpen)
        {
            if (host.Overlays.QueuedDock.Dock.HandleKey(key))
            {
                host._wake.Writer.TryWrite(null);
            }

            return;
        }

        if (host.SettingsFlow.Window.Visible)
        {
            if (host.SettingsFlow.Window.HandleKey(key))
            {
                host._wake.Writer.TryWrite(null);
            }

            return;
        }

        // #3617: modal barriers are declarative key contexts. The active
        // context is selected in the SAME order as the barrier chain below
        // (terminal → sheet → markup → image → onboarding → palette → setup),
        // so the priority is unchanged. A gesture bound by the host dispatches
        // its OPAQUE action id here; a miss falls through to the modal's own
        // handler, which still swallows the key. KeyContext owns no callbacks
        // and no action vocabulary — ChatKeyMap keeps the composer names and
        // LeaderKeyRouter keeps the chords.
        EngineInput.KeyContext? modalCtx = _keyContexts.Active(new ReplModalState(
            host.FloatingTerminal.IsAttached,
            host.Sheet.IsOpen,
            host.Annotate.MarkupOpen,
            host.Images.Visible,
            host.Onboarding.Active,
            host._palette.Model.Visible,
            host.Screen.SetupChecklist.Visible));
        if (modalCtx is not null && modalCtx.TryMatch(ToEngineKey(key), out var modalHit))
        {
            // The annotation owner runs the gesture's host effect (save/send/
            // open-from-image). Every matched gesture is swallowed: panels (and
            // the agent) beneath the modal starve, exactly as before.
            await host.Annotate.HandleModalGestureAsync(modalHit.ActionId, key.EventType, ct).ConfigureAwait(false);
            return;
        }

        // Floating terminal pane (issue #1491): while attached it owns input —
        // a full barrier like the image/markup modals. The detach chord is
        // offered through the dedicated LeaderKeyRouter first; everything else
        // (including other leader chords) is fed to the live session or
        // swallowed, so no key can leak into the composer beneath. Detaching
        // simply ends this branch: the next key flows to the composer again,
        // which is the focus-return contract. The session object is untouched
        // by detach, so re-attaching returns the same live history/process.
        if (host.FloatingTerminal.IsAttached)
        {
            if (host._terminalLeader.HandleKey(key, Environment.TickCount64))
            {
                host._wake.Writer.TryWrite(null);
                return;
            }

            host.FloatingTerminal.FeedKey(ToEngineKey(key));
            host._wake.Writer.TryWrite(null);
            return;
        }

        // Sheet (issue #2376): an open sheet owns the keystroke like the other
        // modal overlays. SheetOverlay.HandleKey consumes Escape (close) and
        // Tab / Shift+Tab (the FocusRouter trap); every other key is swallowed
        // here, so nothing beneath the modal barrier receives it. The host
        // calls the sheet directly — no new overlay key route is introduced.
        if (host.Sheet.IsOpen)
        {
            _ = host.Sheet.HandleKey(key);
            host._wake.Writer.TryWrite(null);
            return;
        }

        // Image zoom viewer (issue #387) is MODAL, so it forms the outermost
        // input barrier: it claims keys BEFORE the palette, the setup guide,
        // the approval gate, the tool cards and the composer — a zoomed
        // screenshot must never be typed into, and no key may reach the agent
        // while it is up. Esc/q/Enter close; +/-/arrows zoom. An unconsumed
        // key is still swallowed (the barrier contract: panels beneath starve).
        //
        // The markup overlay (issue #400) sits one step further out: it opens
        // FROM the viewer (which hides underneath) and carries the same
        // barrier contract — consumed gestures dispatch store messages
        // (the session lives in HarborUiState, transitions in the reducer),
        // everything else is swallowed. Its Ctrl+S / Ctrl+Enter host effects
        // are now markup-context bindings dispatched above (#3617), so the
        // reducer stays pure; ReplAnnotateController owns the key capture.
        if (host.Annotate.HandleMarkupKey(key))
        {
            return;
        }

        if (host.Images.Visible)
        {
            // The `m` annotate gesture is an image-context binding dispatched
            // above (#400 store-continuation unchanged). Every other key still
            // goes to the viewer, which swallows what it does not consume.
            if (host.Images.HandleKey(key))
            {
                host._wake.Writer.TryWrite(null);
            }

            return;
        }

        // Onboarding flow (issue #1248, slice 1): modal dialog — while it is
        // up every key belongs to it, so typing never reaches the composer.
        if (await host.Onboarding.HandleKeyAsync(key, ct).ConfigureAwait(false))
        {
            host._wake.Writer.TryWrite(null);
            return;
        }

        // The screen dialog is a modal barrier too: route the key to it and
        // swallow it even when the dialog itself ignores it.
        if (host.Screen.Dialog.Visible)
        {
            if (host.Screen.Dialog.HandleKey(key))
            {
                host._wake.Writer.TryWrite(null);
            }

            return;
        }

        if (host._palette.Model.Visible)
        {
            if (key.EventType == KeyEventType.Press
                && key.Key == KeyCode.Char
                && key.Character.Value == ' '
                && host.Commands.TryToggleSelectedPanelRow())
            {
                host._wake.Writer.TryWrite(null);
                return;
            }

            // A slash palette query that already carries arguments (/cd /path,
            // /attach img.png, /cost-alert 1.50) is a complete slash line, not
            // a fuzzy row search: submit it instead of dropping the arguments.
            if (host._palette.Model.CurrentBreadcrumb == "slash"
                && key.Key == KeyCode.Enter
                && key.EventType == KeyEventType.Press)
            {
                if (host._palette.Model.Query.Contains(' '))
                {
                    string raw = "/" + host._palette.Model.Query.Trim();
                    host._palette.Model.Hide();
                    await host.Pipeline.SubmitSlashAsync(raw, ct).ConfigureAwait(false);
                    host._wake.Writer.TryWrite(null);
                    return;
                }

                string trimmed = host._palette.Model.Query.Trim();
                if (SlashCommandCatalog.Find(trimmed) is { } descriptor
                    && !descriptor.Allows(CommandSurface.Slash))
                {
                    host._palette.Model.Hide();
                    host.Bridge.AppendSystemLine(
                        $"/{trimmed} is a Ctrl+P palette command — press Ctrl+P to open {descriptor.DisplayTitle}.");
                    host._wake.Writer.TryWrite(null);
                    return;
                }
            }

            if (host._palette.HandleKey(key))
            {
                // Frame-carried continuations: no host-side stacks. Esc/Hide drops
                // a frame together with its continuation — nothing leaks.
                if (host._palette.Model.TakePendingCommit() is { } commit)
                {
                    await commit.Handler(commit.Item, ct).ConfigureAwait(false);
                }
                else if (host._palette.Model.TakePendingInput() is { } input)
                {
                    await input.Handler(input.Value, ct).ConfigureAwait(false);
                }

                host._wake.Writer.TryWrite(null);
                return;
            }

            // Modal barrier: unhandled keys never leak into the composer. The
            // palette/jump toggle chords stay live so the same shortcut can
            // close or replace the open palette.
            bool toggleChord = KeyEventMapper.TryMap(key, out var paletteDto)
                && (host._keyMap.Resolve(KeyEventAdapter.ToUiKey(paletteDto), host._replStore.State)
                    is ChatAction.TogglePalette or ChatAction.JumpPalette);
            if (!toggleChord)
            {
                return;
            }
        }

        // Setup checklist (issue #383): the centered guide is a modal barrier.
        // Dismiss keys (Esc/q/?/Enter) close it through the controller and every
        // other key is swallowed here so nothing reaches the composer beneath.
        if (host.Screen.SetupChecklist.Visible)
        {
            _ = host.Setup.HandleKey(key);
            host._wake.Writer.TryWrite(null);
            return;
        }

        if (host.Screen.Shell.SupportsShell
            && key.EventType == KeyEventType.Press
            && key.Key == KeyCode.Char
            && key.Character.Value is 'd' or 'D'
            && (key.Modifiers & KeyModifiers.Ctrl) != 0
            && (key.Modifiers & KeyModifiers.Shift) != 0
            && (key.Modifiers & (KeyModifiers.Alt | KeyModifiers.Meta)) == 0)
        {
            host.Panels.ToggleShellDockPanel();
            host._wake.Writer.TryWrite(null);
            return;
        }

        if (key.EventType == KeyEventType.Press
            && key.Key == KeyCode.Char
            && (key.Character.Value is 's' or 'S')
            && (key.Modifiers == KeyModifiers.Ctrl
                || key.Modifiers == (KeyModifiers.Ctrl | KeyModifiers.Shift)))
        {
            await ReplSessionSwitch.ShowSwitchListAsync(host, ct).ConfigureAwait(false);
            host._wake.Writer.TryWrite(null);
            return;
        }

        if (key.EventType == KeyEventType.Press
            && key.Key == KeyCode.Char
            && key.Character.Value == 'b'
            && key.Modifiers == KeyModifiers.Ctrl)
        {
            host.Shell.ToggleSidebar();
            host._wake.Writer.TryWrite(null);
            return;
        }

        if (host.Screen.Shell.SupportsShell
            && key.EventType == KeyEventType.Press
            && key.Key == KeyCode.Char
            && key.Character.Value is 'b' or 'B'
            && (key.Modifiers & KeyModifiers.Ctrl) != 0
            && (key.Modifiers & KeyModifiers.Shift) != 0
            && (key.Modifiers & (KeyModifiers.Alt | KeyModifiers.Meta)) == 0)
        {
            host.Shell.ToggleContextSidebar();
            host._wake.Writer.TryWrite(null);
            return;
        }

        if (host.Screen.Shell.SupportsShell
            && key.EventType == KeyEventType.Press
            && key.Key == KeyCode.Char
            && key.Character.Value == 'n'
            && key.Modifiers == KeyModifiers.Ctrl)
        {
            await new NewSessionCommand()
                .ExecuteAsync(new TuiCommandContext(host, "new"), ct).ConfigureAwait(false);
            host._wake.Writer.TryWrite(null);
            return;
        }

        if (await TryHandleShellSidebarKeyAsync(key, ct).ConfigureAwait(false))
        {
            host._wake.Writer.TryWrite(null);
            return;
        }

        if (host.Screen.Shell.SupportsShell
            && key.EventType == KeyEventType.Press
            && key.Key == KeyCode.Tab
            && key.Modifiers == KeyModifiers.None
            && host.Panels.ShellPanelFocused)
        {
            host.Panels.ExitShellPanelFocus();
            return;
        }

        // Esc closes the active panel only while the panel owns key focus.
        // With focus in the composer or a modal, the normal cancel/quit
        // priority stays in charge and the unfocused dock keeps its panel.
        if (host.Screen.Shell.SupportsShell
            && key.EventType == KeyEventType.Press
            && key.Key == KeyCode.Escape
            && host.Panels.ShellPanelFocused
            && host.Panels.TryCloseShellPanel())
        {
            return;
        }

        if (host.Screen.Shell.SupportsShell && host.Panels.ShellPanelFocused)
        {
            if (KeyEventMapper.TryMap(key, out var panelShortcutDto)
                && host.Panels.TryTogglePanelShortcut(KeyEventAdapter.ToUiKey(panelShortcutDto)))
            {
                host._wake.Writer.TryWrite(null);
                return;
            }

            if (key.EventType == KeyEventType.Press
                && key.Key == KeyCode.Char
                && key.Character.Value is 'q' or 'Q'
                && !key.Modifiers.IsCommandModifier())
            {
                _ = host.Panels.TryCloseShellPanel();
                host._wake.Writer.TryWrite(null);
                return;
            }

            if (KeyEventMapper.TryMap(key, out var panelDto)
                && host.Panels.RouteFocusedPanelKey(KeyEventAdapter.ToUiKey(panelDto)))
            {
                host._wake.Writer.TryWrite(null);
                return;
            }
        }

        // Image zoom viewer OPEN gesture (issue #387): a plain Enter on an empty
        // composer opens the viewer on the newest image row. Routed before the
        // tool-card expand gesture so an image that is the newer of the two
        // wins — a screenshot is the thing you asked to look at. The viewer
        // owns no scroll/selection/HarborUiState, so closing it hands the feed back
        // exactly as it was: nothing to restore, nothing to leak.
        if (host._composer.Buffer.AsSpan().IsEmpty
            && host.Bridge.TryOpenImageViewer(key) is { } imageBlock)
        {
            host.Images.Show(imageBlock, host.ScreenSession.Images);
            host._replStore.DamageAll();
            host._wake.Writer.TryWrite(null);
            return;
        }

        // Leader chords (ctrl+x …): armed router consumes the leader press and
        // the chord; resolved sync actions run here, slash chords and quick-
        // switch digits hand off to the frame loop for async execution.
        // Msg-bound chords (scroll anchors) additionally dual-write their HarborAppMsg
        // into the TEA store — same dual-write as agent events in LoopAsync.
        if (host._leader.HandleKey(key, Environment.TickCount64))
        {
            if (host._leader.TakePendingMsg() is { } chordMsg)
            {
                _ = host._replStore.Dispatch(chordMsg);
            }

            if (host._leaderSlash is { } leaderSlash)
            {
                host._leaderSlash = null;
                await host.Commands.ExecutePaletteItemAsync(new CommandItem(leaderSlash, leaderSlash), ct).ConfigureAwait(false);
            }

            if (host._quickSwitchChord is { } chord)
            {
                host._quickSwitchChord = null;
                await host.Sessions.SwitchToSlotAsync(chord, ct).ConfigureAwait(false);
            }

            host._wake.Writer.TryWrite(null);
            return;
        }

        // Permission gate outranks the composer while one is pending: y/n/a/
        // Enter/Esc resolve the card and never leak into prompt editing.
        if (host.Bridge.TryRouteApprovalKey(key))
        {
            host._wake.Writer.TryWrite(null);
            return;
        }

        // Sub-agent card: while its transcript is open keys navigate/close it;
        // with an empty composer Enter opens the transcript and space toggles.
        if ((host._composer.Buffer.AsSpan().IsEmpty || host.Bridge.HasOpenSubAgentTranscript)
            && host.Bridge.TryRouteSubAgentCardKey(key))
        {
            host._wake.Writer.TryWrite(null);
            return;
        }

        // Tool cards: plain Enter on an empty composer toggles the newest
        // feed card instead of submitting empty input. Non-empty composer
        // keeps the submit path below.
        if (host._composer.Buffer.AsSpan().IsEmpty && host.Bridge.TryRouteToolCardKey(key))
        {
            host._wake.Writer.TryWrite(null);
            return;
        }

        if (MapTabShortcut(key, host._replStore.State.Chat.TabStrip) is { } tabShortcutMsg)
        {
            HarborEffect tabShortcutEffect = host._replStore.Dispatch(tabShortcutMsg);
            host.Tabs.RunEffect(tabShortcutEffect);
            host._wake.Writer.TryWrite(null);
            return;
        }

        // Epic C dual-write: every key that reaches the composer is resolved
        // through the central ChatKeyMap (char-aware Binding + None-exact
        // Matches live there — this shell adds no key→action branches) and
        // dual-written to the TEA store as KeyInput. Intercepts above
        // (palette/leader/gates) consumed their keys first so they never
        // pollute store input. Most returned effects are sunk on purpose:
        // submit executes through Pipeline.SubmitAsync on the composer buffer
        // below. Abort / quit are the exception — they run as host effects just
        // below, where the resolved ChatAction is dispatched ONCE and the
        // reducer's busy/idle decision is honoured. Falling through to the
        // dispatch here as well would fire those effects twice.
        if (KeyEventMapper.TryMap(key, out var dto))
        {
            var uiKey = KeyEventAdapter.ToUiKey(dto);
            if (host.Panels.TryTogglePanelShortcut(uiKey))
            {
                host._wake.Writer.TryWrite(null);
                return;
            }

            // Resolved against the live state: Ctrl+Tab is shared with panel
            // cycling and only means "next tab" while a multi-tab strip is open
            // (#389). A host that passes no snapshot gets the pre-#389 mapping.
            var resolved = host._keyMap.Resolve(uiKey, host._replStore.State);
            if (resolved != ChatAction.None)
            {
                // Host-effect chords (#3615): the keymap is the single source of
                // "which key does what", but these actions are impure — open a
                // palette, hand the terminal to $EDITOR — so the HOST runs them
                // and the reducer stays a pure fold (no KeyActionRegistry entry).
                switch (resolved)
                {
                    case ChatAction.TogglePalette:
                        if (host._palette.Model.Visible)
                            host._palette.Model.Hide();
                        else
                            host.Commands.OpenCommandPalette();
                        host._wake.Writer.TryWrite(null);
                        return;

                    case ChatAction.JumpPalette:
                        // #857 jump-frame behavior unchanged: only the jump frame
                        // toggles closed; any other visible frame (ctrl+p's list,
                        // /tree) survives a Ctrl+J. The bare-LF alias stays on the
                        // keymap for hosts that do not use this loop.
                        if (host._palette.Model.Visible && host._palette.Model.CurrentBreadcrumb == JumpCommand.Breadcrumb)
                            host._palette.Model.Hide();
                        else
                            await host.Commands.ExecutePaletteItemAsync(
                                new CommandItem(JumpCommand.CommandId, JumpCommandTitle), ct).ConfigureAwait(false);
                        host._wake.Writer.TryWrite(null);
                        return;

                    case ChatAction.OpenExternalEditor when key.EventType == KeyEventType.Press:
                        // Press-only so a held chord cannot spawn several children.
                        await host.OpenExternalEditorAsync(ct).ConfigureAwait(false);
                        host._wake.Writer.TryWrite(null);
                        return;

                    case ChatAction.OpenSlashPalette:
                        // The chord opens the palette only while the composer is
                        // empty. With text already typed '/' stays an ordinary
                        // character: fall through to the composer below instead.
                        if (host._composer.Buffer.IsEmpty)
                        {
                            host.Commands.OpenSlashPalette();
                            host._wake.Writer.TryWrite(null);
                            return;
                        }
                        break;

                    case ChatAction.Abort when host._composer.Buffer.IsEmpty:
                    case ChatAction.Quit when !host._composer.Dictation.IsActive:
                        // Ctrl+C on a non-empty composer is readline clear
                        // (ComposerController owns that branch), and Escape
                        // while dictating belongs to the cancel path below.
                        // Otherwise both gestures mean "abort the running turn,
                        // else quit" — the reducer's Quit fold. The host effect
                        // runs in HandleAbortGesture, which returns before the
                        // dispatch at the bottom of this block. Held keys send
                        // Repeat events: only Press starts a gesture.
                        if (key.EventType == KeyEventType.Press)
                        {
                            HandleAbortGesture(resolved, uiKey);
                        }

                        host._wake.Writer.TryWrite(null);
                        return;
                }

                // Ctrl+C with a non-empty composer is readline clear: the composer
                // owns that edit below and dispatching Abort would fold the
                // transcript into a spurious abort state. Every other resolved
                // action still dual-writes to the store as before.
                if (resolved != ChatAction.Abort || host._composer.Buffer.IsEmpty)
                {
                    int tabsBefore = host._replStore.State.Chat.TabStrip.Tabs.Length;
                    var effect = host._replStore.Dispatch(new HarborAppMsg.KeyInput(resolved, uiKey));
                    if (host.Screen.Shell.SupportsShell && host.Panels.ShellPanelFocused)
                    {
                        host.Panels.SyncFocusedPanelHint();
                    }

                    // The one exception to the sink-the-effect rule above: the strip
                    // actions are effect-driven, because the reducer resolves the
                    // target session and the host performs the switch. Dropping the
                    // effect here would make Ctrl+Tab and Ctrl+W look like no-ops.
                    if (effect is HarborEffect.ActivateSession or HarborEffect.RequestOpenSession)
                        host.Tabs.RunEffect(effect);
                    if (resolved == ChatAction.CloseTab)
                        host.Tabs.HandleTabStripAfterMutation(tabsBefore);
                }
            }
        }

        // A focused panel owns text input: global chords, approvals, cards and
        // the keymap above ran first, but plain text must never edit the
        // composer underneath.
        if (host.Screen.Shell.SupportsShell && host.Panels.ShellPanelFocused)
        {
            host._wake.Writer.TryWrite(null);
            return;
        }

        // Esc cancels a live dictation session and restores the exact draft that
        // was in the composer before Ctrl+D. After the modal barriers, before the
        // composer: the cancel key must not edit text or open a panel.
        if (host._composer.Dictation.IsActive
            && key.Key == KeyCode.Escape
            && key.EventType == KeyEventType.Press)
        {
            await host._composer.CancelDictationAsync().ConfigureAwait(false);
            host._wake.Writer.TryWrite(null);
            return;
        }

        var action = host._vim.HandleKey(key, host._composer);
        switch (action)
        {
            case ComposerAction.DictationToggle:
            {
                bool started = await host._composer
                    .ToggleDictationAsync(host.Agent.IsRunning(), ct).ConfigureAwait(false);
                if (host._composer.DictationRejection is { } rejection)
                {
                    host.Bridge.AppendSystemLine($"⚠ {rejection}");
                }
                else if (started && !host._composer.SpeechToText.IsAvailable)
                {
                    host.Bridge.AppendSystemLine(
                        "◉ dictation started — offline backend captures no audio; Ctrl+D again to stop, Esc to cancel.");
                }

                host._wake.Writer.TryWrite(null);
                break;
            }

            case ComposerAction.Submitted:
                // #3111: record BEFORE SubmitAsync — it calls TakeText(), which
                // clears the buffer. The text still in the buffer here is the
                // exact line the user submitted, keyed to the live session.
                host.AbortGesture.Reset();
                host.PromptHistory.Record(host.SessionModel.Id, host._composer.Buffer.SnapshotText());
                await host.Pipeline.SubmitAsync(ct).ConfigureAwait(false);
                break;

            case ComposerAction.Edited:
                // #2354: a plain composer edit touches only the composer row.
                // Narrow the conservative input-time broad mark to that one
                // subgraph so the frame diffs a single row, not the screen.
                host._replStore.NarrowDamageTo(ComposerPanel.DefaultId);
                if (!host.Overlays.FilePicker.Visible
                    && host._composer.Buffer.TryScanAutocomplete(out AutocompleteTrigger trigger)
                    && trigger.Mode == AutocompleteMode.Reference
                    && trigger.QueryLength == 0)
                {
                    await host.Overlays.FilePicker.OpenAsync(ct).ConfigureAwait(false);
                }

                break;

        }
    }

    /// <summary>
    ///     Ctrl+C / Escape host effect. The reducer owns the busy split (Quit
    ///     folds to abort while a turn runs, to quit when idle), so this host
    ///     reads the resolved <see cref="ChatAction"/> only for the Ctrl+C
    ///     confirmation window and no longer duplicates an <c>IsRunning()</c>
    ///     branch. The first idle Ctrl+C hints, the second within the window
    ///     quits (#49 PR1).
    /// </summary>
    private void HandleAbortGesture(ChatAction resolved, UiKey uiKey)
    {
        // Both gestures express "leave the turn, or the app when idle" — exactly
        // the Quit fold in KeyActionRegistry. Dispatching Quit (not the resolved
        // Abort, which always aborts even when idle) is what keeps the busy/idle
        // decision in the reducer instead of a host IsRunning check.
        var effect = host._replStore.Dispatch(new HarborAppMsg.KeyInput(ChatAction.Quit, uiKey));

        if (effect is HarborEffect.AbortAgent)
        {
            // #49 PR1: single cancellation ingress — the coordinator orders this
            // against any in-flight approval decision and unblocks its waiter.
            host.AbortGesture.Reset();
            host.Coordinator.RequestCancel(host.Agent);
            host.Pipeline.AbortAndRestoreQueuedToComposer(); // abort drops the queue but returns the newest payload to the composer (O7 #1176) — never sent after a kill
            host.NotifyMascotQuip(MascotQuipEvent.Abort);
            host.Bridge.AppendSystemLine(resolved == ChatAction.Abort
                ? "^C — прерываю текущий ход…"
                : "Esc — прерываю текущий ход…");
            return;
        }

        if (resolved == ChatAction.Abort)
        {
            // The reducer has already decided this is an idle quit; the
            // double-press window lives in the gesture tracker.
            long now = Environment.TickCount64;
            if (!host.AbortGesture.TryConfirmQuit(now))
            {
                host.Bridge.AppendSystemLine("^C — ещё раз для выхода");
                return;
            }

            ReplInputLoopLog.SecondIdleAbortQuitting(host.Log);
        }

        host._quitRequested = true;
    }
}

/// <summary>
///     SG9: BCL <c>[LoggerMessage]</c> delegates for <see cref="ReplInputLoop" />.
///     Templates, levels and operands are 1-to-1 with the former <c>LogX</c> calls.
/// </summary>
internal static partial class ReplInputLoopLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Second idle Ctrl+C — quitting CellForge REPL")]
    public static partial void SecondIdleAbortQuitting(ILogger logger);
}
