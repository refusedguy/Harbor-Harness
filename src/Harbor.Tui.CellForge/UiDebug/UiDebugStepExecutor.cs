using System.Globalization;
using System.Text;
using System.Text.Json;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Input;
using Harbor.Tui.CellForge.Mascot;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Services;
using Harbor.Ui.Framework.State;

namespace Harbor.Tui.CellForge.UiDebug;

/// <summary>
///     Executes declarative UI debug scenario steps against the headless host,
///     owning stream/sequence state, copy input and frame orchestration.
/// </summary>
internal sealed partial class UiDebugStepExecutor
{
    private readonly UiDebugHost _host;
    private readonly UiDebugCopyTracker _copy;
    private readonly UiDebugFrameRenderer _renderer;
    private readonly UiDebugSnapshotCapturer _capturer;
    private readonly UiDebugInputRouter _input;
    private readonly StringBuilder _streamText = new();
    private int _streamGeneration;
    private string _streamId = "stream-0";
    private int _subAgentToolSeq;
    private int _subAgentMessageSeq;

    public UiDebugStepExecutor(UiDebugHost host)
    {
        _host = host;
        _copy = new UiDebugCopyTracker(host.Screen.Toasts);
        _renderer = new UiDebugFrameRenderer(host, _copy);
        _capturer = new UiDebugSnapshotCapturer(host, _copy);
        _input = new UiDebugInputRouter(host, _copy);
        if (!string.IsNullOrWhiteSpace(host.Scenario.Panel))
        {
            _ = ApplyPanelOpen(host.Scenario.Panel!.Trim());
        }

        if (!string.IsNullOrWhiteSpace(host.Scenario.Overlay))
        {
            _ = ApplyOverlayOpen(host.Scenario.Overlay!.Trim());
        }

        host.DamageAll();
    }

    public Result<Maybe<UiDebugSnapshot>> Apply(UiDebugStep step)
    {
        var frames = new List<UiDebugSnapshot>();
        Result result = ApplyStep(step, frames);
        if (result.IsFailure)
        {
            return result.ConvertFailure<Maybe<UiDebugSnapshot>>();
        }

        Maybe<UiDebugSnapshot> last = frames.Count > 0
            ? Maybe.From(frames[^1])
            : Maybe<UiDebugSnapshot>.None;
        return Result.Success(last);
    }

    public Result<IReadOnlyList<UiDebugSnapshot>> Run()
    {
        var frames = new List<UiDebugSnapshot>();
        foreach (UiDebugStep step in _host.Scenario.StepList)
        {
            Result result = ApplyStep(step, frames);
            if (result.IsFailure)
            {
                return result.ConvertFailure<IReadOnlyList<UiDebugSnapshot>>();
            }
        }

        return Result.Success<IReadOnlyList<UiDebugSnapshot>>(frames);
    }

    private Result ApplyStep(UiDebugStep step, List<UiDebugSnapshot> frames)
    {
        string op = UiDebugStepParser.Normalize(step.Op);
        if (op is "key" or "text" or "paste" or "mouse" or "resize" or "theme" or "reducedmotion"
            or "reconnect" or "collapseall" or "expandall" or "toggletool" or "toggletoolcard"
            or "scroll" or "scrolltop" or "scrollend" or "toast" or "copy" or "toasttick"
            or "opendialog" or "closedialog" or "focuspanel" or "panelvisible" or "stats"
            or "palette" or "openpalette" or "closepalette" or "opentab" or "closetab"
            or "activatetab" or "selecttab" or "system" or "mode" or "status"
            or "settings" or "opensettings" or "closesettings"
            or "mascotpack" or "quip" or "boop"
            or "toolread" or "tooledit" or "toolbash" or "compacting" or "dealwithit"
            or "cachehit" or "highcontext"
            or "mascotstate" or "mascotcandidate" or "mascotcolor"
            or "subagentstart" or "subagenttool" or "subagentstats" or "subagenttranscript" or "subagentend"
            or "openpanel" or "closepanel" or "resizepanel" or "paneldir"
            or "demosessions" or "diagnostics"
            or "settingscategory" or "settingssearch"
            or "openmodelpicker" or "modelpicker" or "closemodelpicker"
            or "opensessionpicker" or "sessionpicker" or "closesessionpicker"
            or "openproviderauth" or "providerauth" or "closeproviderauth"
            or "opencontext" or "contextbreakdown" or "closecontext"
            or "openfilepicker" or "filepicker" or "closefilepicker"
            or "closeoverlay" or "closemodal")
        {
            // Mirrors the host: input, chrome and sidebar/usage updates take
            // the conservative full-scan path; pure timeline events let the
            // timeline's own damage ledger choose hinted vs full scan.
            _host.Store.DamageAll();
        }

        switch (op)
        {
            case "redraw":
            case "damageall":
                _host.RequestFullRedraw();
                return Result.Success();

            case "frame":
            {
                int count = Math.Max(1, step.Count ?? 1);
                for (int i = 0; i < count; i++)
                {
                    UiDebugFrameCapture capture = _renderer.RenderFrame();
                    frames.Add(_capturer.Capture(capture));
                }

                return Result.Success();
            }

            case "tick":
            {
                int count = Math.Max(1, step.Count ?? 1);
                long stepMs = Math.Max(1, step.Ms ?? 16);
                for (int i = 0; i < count; i++)
                {
                    _host.Clock.Advance(stepMs);
                    _host.Bridge.Tick(_host.Clock.NowMs);
                }

                return Result.Success();
            }

            case "key":
            {
                if (string.IsNullOrWhiteSpace(step.Key))
                {
                    return Result.Failure("key step requires 'key'");
                }

                if (!UiDebugStepParser.TryParseKey(step.Key, out KeyEvent key, out string? error))
                {
                    return Result.Failure(error!);
                }

                _input.HandleKey(key);
                return Result.Success();
            }

            case "text":
                _input.SendText(step.Text ?? string.Empty);
                return Result.Success();

            case "paste":
            {
                if (_host.Screen.Dialog.Visible
                    || _host.Screen.ImageViewer.Visible
                    || _host.Screen.Sheet.IsOpen
                    || _host.Screen.Markup.Visible
                    || _host.Screen.Tree.Overlays.HasModalBarrier)
                {
                    return Result.Success();
                }

                PasteSanitizeResult sanitized = PasteSanitizer.Sanitize(step.Text ?? string.Empty);
                _host.Composer.RestoreToComposer(sanitized.Text);
                return Result.Success();
            }

            case "mouse":
                _input.RouteMouse(step);
                return Result.Success();

            case "resize":
            {
                int cols = step.Cols ?? _host.Cols;
                int rows = step.Rows ?? _host.Rows;
                if (cols <= 0 || rows <= 0)
                {
                    return Result.Failure("resize requires positive cols and rows");
                }

                _host.Resize(cols, rows);
                return Result.Success();
            }

            case "theme":
            {
                string themeName = step.Theme ?? step.Name ?? "harbor-dark";
                _host.ApplyTheme(themeName);
                return Result.Success();
            }

            case "reducedmotion":
                _host.SetReducedMotion(step.Value ?? true);
                return Result.Success();

            case "history":
            case "reconnect":
                HandleAgentStart(step.Messages, step.SessionId, step.ContextWindow);
                return Result.Success();

            case "startstream":
            {
                string sid = string.IsNullOrWhiteSpace(step.SessionId) ? _host.ActiveSessionId : step.SessionId!;
                _streamGeneration++;
                _streamId = "stream-" + _streamGeneration.ToString(CultureInfo.InvariantCulture);
                _streamText.Clear();
                AssistantMessage empty = AssistantMessage.Empty(sid, _host.Scenario.Model);
                FeedSync(new MessageStartEvent(empty));
                return Result.Success();
            }

            case "delta":
            {
                string delta = step.Text ?? string.Empty;
                _streamText.Append(delta);
                AssistantMessage partial = AssistantMessage.Empty(_host.ActiveSessionId, _host.Scenario.Model);
                FeedSync(new MessageUpdateEvent(new TextDeltaEvent(_streamId, delta), partial));
                return Result.Success();
            }

            case "endstream":
            {
                string text = _streamText.ToString();
                var parts = new List<ContentPart>();
                if (text.Length > 0)
                {
                    parts.Add(new TextPart(text));
                }

                var message = new AssistantMessage(
                    _streamId,
                    _host.ActiveSessionId,
                    DateTimeOffset.UnixEpoch,
                    parts,
                    StopReason.Stop,
                    new Usage(0, 0),
                    _host.Scenario.Model);
                FeedSync(new MessageEndEvent(message));
                return Result.Success();
            }

            case "toolstart":
            {
                string id = string.IsNullOrWhiteSpace(step.Id) ? "tc1" : step.Id!;
                string tool = string.IsNullOrWhiteSpace(step.Tool) ? "bash" : step.Tool!;
                string args = string.IsNullOrWhiteSpace(step.Args) ? "{}" : step.Args!;
                try
                {
                    using JsonDocument document = JsonDocument.Parse(args);
                    FeedSync(ToolExecutionStartEvent.Create(id, tool, document.RootElement));
                }
                catch (JsonException ex)
                {
                    return Result.Failure("invalid tool args JSON: " + ex.Message);
                }

                return Result.Success();
            }

            case "toolend":
            {
                string id = string.IsNullOrWhiteSpace(step.Id) ? "tc1" : step.Id!;
                bool isError = step.IsError ?? false;
                var result = new ToolResult(step.Output ?? string.Empty, isError);
                FeedSync(new ToolExecutionEndEvent(id, result, isError));
                return Result.Success();
            }

            case "approval":
            {
                string tool = string.IsNullOrWhiteSpace(step.Tool) ? "bash" : step.Tool!;
                _ = _host.Bridge.RequestApprovalGate(tool, step.Detail ?? string.Empty, step.Id);
                return Result.Success();
            }

            case "agentend":
                FeedSync(new AgentEndEvent(Array.Empty<AgentMessage>(), step.Cancelled ?? false));
                return Result.Success();

            case "agenterror":
                FeedSync(new AgentErrorEvent(step.Message ?? step.Text ?? "error"));
                return Result.Success();

            case "stepfinish":
            {
                int input = step.InputTokens ?? 0;
                int output = step.OutputTokens ?? 0;
                int? cacheRead = step.CacheRead is { } read ? ClampToInt(read) : null;
                int? cacheWrite = step.CacheWrite is { } write ? ClampToInt(write) : null;
                var usage = new Usage(input, output, null, cacheRead, cacheWrite);
                string sid = string.IsNullOrWhiteSpace(step.SessionId) ? _host.ActiveSessionId : step.SessionId!;
                AssistantMessage partial = AssistantMessage.Empty(sid, _host.Scenario.Model);
                FeedSync(new MessageUpdateEvent(new StepFinishEvent(0, "stop", usage), partial) { Timestamp = _host.Clock.Now });
                _host.RecordStepFinishUsage(sid, input);
                return Result.Success();
            }

            case "stats":
            {
                string sid = string.IsNullOrWhiteSpace(step.SessionId) ? _host.ActiveSessionId : step.SessionId!;
                var metadata = new SessionMetadata(
                    (decimal)(step.CostUsd ?? 0),
                    step.InputTokens ?? 0,
                    step.OutputTokens ?? 0,
                    0,
                    ClampToInt(step.CacheRead ?? 0),
                    ClampToInt(step.CacheWrite ?? 0),
                    0,
                    null,
                    true);
                FeedSync(new SessionStatsEvent(sid, metadata));
                return Result.Success();
            }

            case "collapseall":
                _ = _host.Bridge.CollapseAllBlocks();
                return Result.Success();

            case "expandall":
                _ = _host.Bridge.ExpandAllBlocks();
                return Result.Success();

            case "toggletool":
            case "toggletoolcard":
            {
                if (string.IsNullOrWhiteSpace(step.Id))
                {
                    return Result.Failure("toggleToolCard requires 'id'");
                }

                _ = _host.Bridge.ToggleToolCard(step.Id!);
                return Result.Success();
            }

            case "scroll":
                _input.DispatchScroll(step.Delta ?? 0);
                return Result.Success();

            case "scrolltop":
                _ = _host.Store.Dispatch(VirtualizedChatTimeline.ScrollTopMsg());
                return Result.Success();

            case "scrollend":
                _ = _host.Store.Dispatch(VirtualizedChatTimeline.ScrollBottomMsg());
                return Result.Success();

            case "toast":
                _host.Screen.Toasts.Show(step.Text ?? string.Empty, UiDebugStepParser.ParseToastKind(step.Kind));
                return Result.Success();

            case "copy":
            {
                if (string.IsNullOrEmpty(step.Text))
                {
                    _host.Screen.Toasts.Show("⧉ нечего копировать", ToastKind.Warning);
                }
                else
                {
                    _copy.CopyText(step.Text!, "scenario");
                }

                return Result.Success();
            }

            case "toasttick":
            {
                int count = Math.Max(1, step.Count ?? 1);
                for (int i = 0; i < count; i++)
                {
                    _host.Screen.Toasts.Tick();
                }

                return Result.Success();
            }

            case "opendialog":
                return ApplyDialogOpen(step);

            case "closedialog":
                _host.Screen.Dialog.Dismiss();
                return Result.Success();

            case "palette":
            case "openpalette":
                return ApplyPaletteOpen(step);

            case "closepalette":
                _host.Palette.Model.Hide();
                return Result.Success();

            case "opentab":
            {
                string rawId = string.IsNullOrWhiteSpace(step.SessionId)
                    ? string.IsNullOrWhiteSpace(step.Id) ? "tab-" + (_host.Store.State.Chat.TabStrip.Tabs.Length + 1).ToString(CultureInfo.InvariantCulture) : step.Id!
                    : step.SessionId!;
                Result<SessionId> sessionId = SessionId.TryCreate(rawId);
                if (sessionId.IsSuccess)
                {
                    SessionId id = sessionId.Value;
                    SessionId? previous = _host.Store.State.Chat.TabStrip.ActiveTabId;
                    string title = string.IsNullOrWhiteSpace(step.Title) ? rawId : step.Title!;
                    var tab = new SessionTab(
                        id,
                        title,
                        WorkingDirectory: step.Detail ?? string.Empty,
                        ShortStatus: step.Kind ?? "idle",
                        IsDirty: step.Dirty ?? false,
                        IsPinned: step.Pinned ?? false,
                        HasError: step.IsError ?? false);
                    _ = _host.DispatchMessage(new ChatAppMsg.OpenTab(tab));
                    if (!(step.Active ?? true) && previous is { } restore)
                    {
                        _ = _host.DispatchMessage(new ChatAppMsg.ActivateTab(restore));
                    }
                    else if ((step.Active ?? true) && !string.Equals(_host.ActiveSessionId, id.Value, StringComparison.Ordinal))
                    {
                        _host.SetActiveSession(id.Value);
                    }

                    return Result.Success();
                }

                return sessionId.ConvertFailure();
            }

            case "closetab":
            {
                string rawId = string.IsNullOrWhiteSpace(step.SessionId) ? step.Id ?? string.Empty : step.SessionId!;
                Result<SessionId> sessionId = SessionId.TryCreate(rawId);
                if (sessionId.IsSuccess)
                {
                    _ = _host.DispatchMessage(new ChatAppMsg.CloseTab(sessionId.Value));
                    return Result.Success();
                }

                return sessionId.ConvertFailure();
            }

            case "activatetab":
            case "selecttab":
            {
                string rawId = string.IsNullOrWhiteSpace(step.SessionId) ? step.Id ?? string.Empty : step.SessionId!;
                Result<SessionId> sessionId = SessionId.TryCreate(rawId);
                if (sessionId.IsSuccess)
                {
                    _ = _host.DispatchMessage(new ChatAppMsg.ActivateTab(sessionId.Value));
                    return Result.Success();
                }

                return sessionId.ConvertFailure();
            }

            case "system":
                _host.Bridge.AppendSystemLine(step.Text ?? string.Empty);
                return Result.Success();

            case "mode":
            {
                _host.StatusVm.Mode = UiDebugStepParser.ParseStatusBarMode(step.Text ?? step.Kind ?? step.Name);
                if (!string.IsNullOrWhiteSpace(step.Detail))
                {
                    _host.StatusVm.Phase = UiDebugStepParser.ParseAgentPhase(step.Detail);
                }

                _ = _host.Store.Dispatch(new ChatAppMsg.StatusChanged(UiDebugStepParser.NormalizeStatusName(_host.StatusVm.Mode)));
                return Result.Success();
            }

            case "status":
            {
                string status = UiDebugStepParser.NormalizeStatusName(step.Text ?? step.Kind ?? step.Name ?? "idle");
                _ = _host.Store.Dispatch(new ChatAppMsg.StatusChanged(status));
                if (_host.StatusVm.Phase is AgentPhase.Succeeded or AgentPhase.Errored or AgentPhase.Thinking or AgentPhase.ToolCall)
                {
                    _host.StatusVm.Phase = AgentPhase.Auto;
                }

                return Result.Success();
            }

            case "settings":
            case "opensettings":
            case "opensettingswindow":
                _host.Palette.Model.Hide();
                _host.SettingsWindow.Open();
                return Result.Success();

            case "closesettings":
            case "closesettingswindow":
                _host.SettingsWindow.Close();
                return Result.Success();

            case "settingscategory":
                return ApplySettingsCategoryStep(step);

            case "settingssearch":
                return ApplySettingsSearchStep(step);

            case "openmodelpicker":
            case "modelpicker":
                return ApplyModelPickerStep(step);

            case "closemodelpicker":
                _host.ModelPicker.Hide();
                return Result.Success();

            case "opensessionpicker":
            case "sessionpicker":
                return ApplySessionPickerStep(step);

            case "closesessionpicker":
                _host.SessionPicker.Hide();
                return Result.Success();

            case "openproviderauth":
            case "providerauth":
                return ApplyProviderAuthStep(step);

            case "closeproviderauth":
                _host.ProviderAuth.Hide();
                return Result.Success();

            case "opencontext":
            case "contextbreakdown":
                _host.ContextBreakdown.Show(BuildContextBreakdownData(step));
                return Result.Success();

            case "closecontext":
                _host.ContextBreakdown.Hide();
                return Result.Success();

            case "openfilepicker":
            case "filepicker":
                _host.FilePicker.Show(UiDebugFixtures.FilePickerItems);
                if (!string.IsNullOrWhiteSpace(step.Text))
                {
                    foreach (System.Text.Rune rune in step.Text!.EnumerateRunes())
                    {
                        _ = _host.FilePicker.HandleKey(KeyEvent.Char(rune));
                    }
                }

                return Result.Success();

            case "closefilepicker":
                _host.FilePicker.Hide();
                return Result.Success();

            case "closeoverlay":
            case "closemodal":
                _host.CloseHostOverlays();
                return Result.Success();

            case "openpanel":
                return ApplyPanelOpen(step.Name ?? step.Text ?? string.Empty);

            case "closepanel":
                return ApplyPanelClose(step.Name ?? step.Text);

            case "resizepanel":
                return ApplyPanelResize(step.Name ?? step.Text ?? string.Empty, step.Delta ?? 0);

            case "paneldir":
                return ApplyPanelDirectory(step.Name ?? string.Empty, step.Text ?? string.Empty);

            case "demosessions":
                return ApplyDemoSessions();

            case "diagnostics":
                return ApplyDemoDiagnostics();

            case "mascotpack":
            {
                string key = UiDebugStepParser.Normalize(step.Name ?? step.Text ?? string.Empty);
                MascotPack next;
                if (_host.CustomPack is not null
                    && (key.Length == 0
                        || key == UiDebugStepParser.Normalize(_host.CustomPack.Id)
                        || key is "custom" or "demo"))
                {
                    next = _host.ActivePack.Id == _host.CustomPack.Id
                        ? (key.Length == 0 ? MascotPack.BuiltIn : _host.CustomPack)
                        : _host.CustomPack;
                }
                else if (key.Length > 0 && key != "builtin" && UiDebugStepParser.IsNamedStartupPack(key))
                {
                    next = MascotPack.ForCandidateName(key);
                }
                else
                {
                    next = MascotPack.BuiltIn;
                }

                _host.ApplyMascotPack(next);
                return Result.Success();
            }

            case "boop":
            {
                if (_host.Screen.Mascot is { } boopPanel)
                {
                    boopPanel.NowMs = _host.Clock.NowMs;
                    boopPanel.BoopCommand();
                }
                else
                {
                    _ = _host.MascotQuips.OnBoop();
                    _host.StatusVm.SignalMascot(MascotReaction.SuccessBounce);
                }

                _ = _host.MascotQuips.OnDealWithIt();
                return Result.Success();
            }

            case "mascotstate":
            {
                string raw = step.Name ?? step.Text ?? step.Kind ?? string.Empty;
                if (string.IsNullOrWhiteSpace(raw))
                {
                    _host.SetMascotState(null);
                }
                else if (UiDebugStepParser.TryParseMascotState(raw, out MascotVisualState parsed))
                {
                    _host.SetMascotState(parsed);
                }
                else
                {
                    return Result.Failure($"unknown mascot state '{raw}'");
                }

                return Result.Success();
            }

            case "mascotcandidate":
            {
                string raw = step.Name ?? step.Text ?? string.Empty;
                if (string.IsNullOrWhiteSpace(raw))
                {
                    return Result.Failure($"unknown mascot candidate '{raw}'");
                }

                if (UiDebugStepParser.IsNamedCanvasCandidate(raw))
                {
                    MascotPack named = MascotPack.ForCandidateName(raw);
                    _host.ApplyMascotPack(named);
                    return Result.Success();
                }

                if (!MascotCandidates.TryParse(raw, out MascotCandidateId candidate))
                {
                    return Result.Failure($"unknown mascot candidate '{raw}'");
                }

                _host.ApplyMascotCandidate(candidate);
                return Result.Success();
            }

            case "mascotcolor":
            {
                string raw = step.Name ?? step.Text ?? string.Empty;
                if (string.IsNullOrWhiteSpace(raw))
                {
                    _host.SetMascotColor(null);
                }
                else if (MascotStateMap.TryParseColorMode(raw, out MascotColorMode parsed))
                {
                    _host.SetMascotColor(parsed);
                }
                else
                {
                    return Result.Failure($"unknown mascot color mode '{raw}'");
                }

                return Result.Success();
            }

            case "quip":
                return ApplyQuipStep(step, UiDebugStepParser.Normalize(step.Name ?? step.Text ?? string.Empty));

            case "toolread" or "tooledit" or "toolbash" or "compacting" or "dealwithit"
                or "cachehit" or "highcontext":
                return ApplyQuipStep(step, op);

            case "focuspanel":
            {
                if (string.IsNullOrWhiteSpace(step.Name))
                {
                    return Result.Failure("focusPanel requires 'name'");
                }

                if (_host.Screen.Tree.TryGetPanel(step.Name!, out Panel? target) && target is not null)
                {
                    foreach (Panel panel in _host.Screen.Tree.Panels)
                    {
                        panel.Focused = ReferenceEquals(panel, target);
                    }

                    return Result.Success();
                }

                return ApplyPanelOpen(step.Name!);
            }

            case "panelvisible":
            {
                if (string.IsNullOrWhiteSpace(step.Name))
                {
                    return Result.Failure("panelVisible requires 'name'");
                }

                if (!_host.Screen.Tree.TryGetPanel(step.Name!, out _))
                {
                    return Result.Failure($"unknown panel '{step.Name}'");
                }

                _host.Screen.Tree.SetVisible(step.Name!, step.Value ?? true);
                return Result.Success();
            }

            case "subagentstart":
            {
                SubAgentCardBlock card = _host.EnsureSubAgentCard();
                string id = string.IsNullOrWhiteSpace(step.Id)
                    ? "sub-" + (card.Tracker.Count + 1).ToString(CultureInfo.InvariantCulture)
                    : step.Id!;
                string role = string.IsNullOrWhiteSpace(step.Name) ? "explore" : step.Name!;
                string model = string.IsNullOrWhiteSpace(step.Title)
                    ? string.IsNullOrWhiteSpace(step.Text) ? _host.Scenario.Model : step.Text!
                    : step.Title!;
                DateTimeOffset at = _host.Clock.Now;
                var prompt = new UserMessage(
                    "sub-user-" + id,
                    id,
                    at,
                    "prompt",
                    role,
                    model);
                FeedSync(new AgentStartEvent(id, [prompt], Kind: SessionKind.Subagent) { Timestamp = at });
                return Result.Success();
            }

            case "subagenttool":
            {
                string id = string.IsNullOrWhiteSpace(step.Id) ? "sub-1" : step.Id!;
                string tool = string.IsNullOrWhiteSpace(step.Tool) ? "read" : step.Tool!;
                string callId = "subcall-" + (++_subAgentToolSeq).ToString(CultureInfo.InvariantCulture);
                DateTimeOffset at = _host.Clock.Now;
                string argsJson = !string.IsNullOrWhiteSpace(step.Args)
                    ? step.Args!
                    : string.IsNullOrWhiteSpace(step.Detail)
                        ? "{}"
                        : "{\"detail\":\""
                            + step.Detail!.Replace("\\", "\\\\", StringComparison.Ordinal)
                                .Replace("\"", "\\\"", StringComparison.Ordinal)
                            + "\"}";
                string model = _host.Scenario.Model;
                FeedSync(new MessageUpdateEvent(
                    new ToolCallStartEvent(callId, tool),
                    AssistantMessage.Empty(id, model)) { Timestamp = at });
                using (JsonDocument document = JsonDocument.Parse(argsJson))
                {
                    ToolExecutionStartEvent started = ToolExecutionStartEvent.Create(callId, tool, document.RootElement);
                    FeedSync(started with { Timestamp = at });
                }

                if (step.IsError is not null || step.Ms is not null)
                {
                    bool isError = step.IsError ?? false;
                    var result = new ToolResult(step.Output ?? (isError ? "error" : "ok"), isError);
                    FeedSync(new ToolExecutionEndEvent(callId, result, isError) { Timestamp = at });
                    if (step.Ms is { } ms)
                    {
                        _host.EnsureSubAgentCard().Tracker.NoteToolEnd(
                            id,
                            callId,
                            isError,
                            TimeSpan.FromMilliseconds(ms),
                            at);
                    }
                }

                return Result.Success();
            }

            case "subagentstats":
            {
                string id = string.IsNullOrWhiteSpace(step.Id) ? "sub-1" : step.Id!;
                var metadata = new SessionMetadata(
                    (decimal)(step.CostUsd ?? 0),
                    step.InputTokens ?? 0,
                    step.OutputTokens ?? 0,
                    0,
                    ClampToInt(step.CacheRead ?? 0),
                    ClampToInt(step.CacheWrite ?? 0),
                    1,
                    null,
                    true);
                FeedSync(new SessionStatsEvent(id, metadata) { Timestamp = _host.Clock.Now });
                return Result.Success();
            }

            case "subagenttranscript":
            {
                string id = string.IsNullOrWhiteSpace(step.Id) ? "sub-1" : step.Id!;
                string text = step.Text ?? step.Output ?? string.Empty;
                DateTimeOffset at = _host.Clock.Now;
                string model = _host.Scenario.Model;
                int seq = ++_subAgentMessageSeq;
                string streamId = "sub-stream-" + seq.ToString(CultureInfo.InvariantCulture);
                FeedSync(new MessageStartEvent(AssistantMessage.Empty(id, model)) { Timestamp = at });
                FeedSync(new MessageUpdateEvent(
                    new TextDeltaEvent(streamId, text),
                    AssistantMessage.Empty(id, model)) { Timestamp = at });
                FeedSync(new MessageEndEvent(AssistantMessage.Empty(id, model)) { Timestamp = at });
                return Result.Success();
            }

            case "subagentend":
            {
                string id = string.IsNullOrWhiteSpace(step.Id) ? "sub-1" : step.Id!;
                SessionStatus status = UiDebugStepParser.ParseSubAgentStatus(step);
                DateTimeOffset at = _host.Clock.Now;
                string model = _host.Scenario.Model;
                if (status == SessionStatus.Error)
                {
                    FeedSync(new AgentErrorEvent("error") { Timestamp = at });
                }

                FeedSync(new AgentEndEvent(
                    [AssistantMessage.Empty(id, model)],
                    Cancelled: status == SessionStatus.Aborted) { Timestamp = at });
                _host.EnsureSubAgentCard().Tracker.UpdateSubAgentStatus(id, status, at);
                return Result.Success();
            }

            default:
                return Result.Failure($"unknown step op '{step.Op}'");
        }
    }

    private Result ApplyDialogOpen(UiDebugStep step)
    {
        _host.Palette.Model.Hide();
        string title = string.IsNullOrWhiteSpace(step.Title) ? "Dialog" : step.Title!;
        string message = step.Message ?? step.Text ?? string.Empty;
        string kind = UiDebugStepParser.Normalize(step.Kind ?? string.Empty);
        if (kind == "approval")
        {
            _host.Screen.Dialog.ShowApproval(
                toolName: string.IsNullOrWhiteSpace(step.Tool) ? "bash" : step.Tool,
                detail: string.IsNullOrWhiteSpace(step.Message) ? step.Detail ?? string.Empty : step.Message,
                diffText: step.Output,
                filePath: step.Args,
                selectedIndex: step.Count ?? 0);
            return Result.Success();
        }

        if (step.Options is { Count: > 0 } options)
        {
            _host.Screen.Dialog.ShowSelect(title, message, options, selectedIndex: step.Count ?? 0);
            return Result.Success();
        }

        switch (kind)
        {
            case "select":
            case "radio":
                return Result.Failure(kind + " dialog requires 'options'");
            case "alert":
                _host.Screen.Dialog.ShowAlert(title, message);
                return Result.Success();
            case "prompt":
                _host.Screen.Dialog.ShowPrompt(title, message, step.Detail ?? string.Empty);
                return Result.Success();
            case "multiline":
                _host.Screen.Dialog.ShowMultiline(title, message, step.Detail ?? string.Empty);
                return Result.Success();
            default:
                _host.Screen.Dialog.ShowConfirm(title, message);
                return Result.Success();
        }
    }

    private void HandleAgentStart(
        IReadOnlyList<UiDebugMessage>? messages,
        string? sessionId,
        int? contextWindow)
    {
        string sid = string.IsNullOrWhiteSpace(sessionId) ? _host.Scenario.SessionId : sessionId!;
        _host.BeginHistory(sid, contextWindow);
        IReadOnlyList<AgentMessage> history = BuildMessages(messages, sid);
        FeedSync(new AgentStartEvent(sid, history));
        _host.RefreshContextStatus();
    }

    private IReadOnlyList<AgentMessage> BuildMessages(
        IReadOnlyList<UiDebugMessage>? messages,
        string sessionId)
    {
        var list = new List<AgentMessage>();
        if (messages is null)
        {
            return list;
        }

        for (int i = 0; i < messages.Count; i++)
        {
            UiDebugMessage message = messages[i];
            string id = string.IsNullOrWhiteSpace(message.Id)
                ? sessionId + "-msg-" + i.ToString(CultureInfo.InvariantCulture)
                : message.Id!;
            if (string.Equals(message.Role, "user", StringComparison.OrdinalIgnoreCase))
            {
                list.Add(new UserMessage(
                    id,
                    sessionId,
                    DateTimeOffset.UnixEpoch,
                    message.Text,
                    _host.Scenario.Agent,
                    _host.Scenario.Model));
            }
            else
            {
                list.Add(new AssistantMessage(
                    id,
                    sessionId,
                    DateTimeOffset.UnixEpoch,
                    [new TextPart(message.Text)],
                    StopReason.Stop,
                    new Usage(0, 0),
                    _host.Scenario.Model));
            }
        }

        return list;
    }

    private void FeedSync(AgentEvent evt)
    {
        ValueTask accepted = _host.Bridge.AcceptAsync(evt);
        if (!accepted.IsCompletedSuccessfully)
        {
            throw new InvalidOperationException(
                "ChatScreenBridge.AcceptAsync must complete synchronously for the headless driver.");
        }

        if (!_host.Bridge.LastAcceptedEventWasChild)
        {
            _ = _host.Store.Dispatch(new ChatAppMsg.Agent(evt));
        }
    }

    private Result ApplyQuipStep(UiDebugStep step, string evt)
    {
        // Scenario quips are synthetic demos; advance the injected clock past
        // the cooldown so each requested event can be observed in one script.
        _host.Clock.AdvanceProviderOnly(MascotQuips.GlobalCooldownMs + 500);
        int count = step.Count ?? 0;
        string tool = string.IsNullOrWhiteSpace(step.Tool)
            ? (string.IsNullOrWhiteSpace(step.Text) ? string.Empty : step.Text!)
            : step.Tool!;
        bool shown = evt switch
        {
            "welcome" => _host.MascotQuips.OnWelcome(),
            "idle" => _host.MascotQuips.Trigger(MascotQuipEvent.Idle, count, true),
            "thinking" => _host.MascotQuips.Trigger(MascotQuipEvent.Thinking, count, true),
            "working" => _host.MascotQuips.Trigger(MascotQuipEvent.Working, count, true),
            "cache" or "cachehit" => _host.MascotQuips.OnCacheHit(count > 0 ? count : 92),
            "permission" => _host.MascotQuips.OnPermissionRequest(),
            "approval" => string.IsNullOrWhiteSpace(tool)
                ? _host.MascotQuips.OnApprovalRequest()
                : _host.MascotQuips.OnApprovalRequest(tool),
            "subagents" => _host.MascotQuips.OnSubagents(count > 0 ? count : 2),
            "longwait" => _host.MascotQuips.OnWaiting(count > 0 ? count : MascotQuips.LongWaitThresholdMs + 500),
            "reconnecting" or "reconnect" => _host.MascotQuips.OnConnectionLost(),
            "restored" or "restore" => _host.MascotQuips.OnConnectionRestored(),
            "context" or "highcontext" => _host.MascotQuips.OnContextUsage(count > 0 ? count : 88),
            "undo" => _host.MascotQuips.OnUndo(),
            "abort" => _host.MascotQuips.OnAbort(),
            "error" => _host.MascotQuips.OnError(),
            "sleep" => _host.MascotQuips.OnSleep(),
            "boop" => _host.MascotQuips.Trigger(MascotQuipEvent.Boop, 0, true),
            "night" => _host.MascotQuips.Trigger(MascotQuipEvent.Night, 0, true),
            "toolread" or "read" => _host.MascotQuips.OnTool(string.IsNullOrWhiteSpace(tool) ? "read" : tool),
            "tooledit" or "edit" => _host.MascotQuips.OnTool(string.IsNullOrWhiteSpace(tool) ? "edit" : tool),
            "toolbash" or "bash" => _host.MascotQuips.OnTool(string.IsNullOrWhiteSpace(tool) ? "bash" : tool),
            "compacting" or "compact" => _host.MascotQuips.OnCompacting(),
            "dealwithit" => _host.MascotQuips.OnDealWithIt(),
            _ => false,
        };
        _ = shown;
        return Result.Success();
    }

    private static int ClampToInt(long value) =>
        (int)Math.Clamp(value, int.MinValue, int.MaxValue);
}
