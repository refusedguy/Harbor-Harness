using Harbor.Abstractions.Models;
using Harbor.Tui.CellForge.Input;
using Harbor.Tui.CellForge.Mascot;
using Harbor.Ui.Framework.Rendering.Input;
using Harbor.Ui.Framework.Services;

using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.DesignSystem;
using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Generic.Widgets;
using Harbor.Tui.CellForge.Panels;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Raster;
using Harbor.Tui.CellForge.Raster.Welcome;
using Harbor.Tui.CellForge.Streaming;
using Harbor.Tui.CellForge.Welcome;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Panels;
using Harbor.Ui.Framework.Rendering;
using Harbor.Ui.Framework.Rendering.Widgets;
using Harbor.Ui.Framework.State;
using EngineCells = Harbor.Tui.CellForge.Rendering;
namespace Harbor.Tui.CellForge.UiDebug;

/// <summary>Parses and normalizes the declarative UI debug scenario DSL into runtime values.</summary>
internal static class UiDebugStepParser
{
    internal static string Normalize(string value) =>
        value.Replace("-", string.Empty, StringComparison.Ordinal)
            .Replace("_", string.Empty, StringComparison.Ordinal)
            .ToLowerInvariant();

    internal static Input.MouseEventType ParseMouseType(string? raw) =>
        Normalize(raw ?? string.Empty) switch
        {
            "press" => Input.MouseEventType.Press,
            "release" => Input.MouseEventType.Release,
            "drag" => Input.MouseEventType.Drag,
            "wheelup" => Input.MouseEventType.WheelUp,
            "wheeldown" => Input.MouseEventType.WheelDown,
            _ => Input.MouseEventType.Click,
        };

    internal static Input.MouseButton ParseMouseButton(string? raw) =>
        Normalize(raw ?? string.Empty) switch
        {
            "middle" => Input.MouseButton.Middle,
            "right" => Input.MouseButton.Right,
            "none" => Input.MouseButton.None,
            _ => Input.MouseButton.Left,
        };

    internal static StatusBarMode ParseStatusBarMode(string? raw) =>
        Normalize(raw ?? string.Empty) switch
        {
            "running" => StatusBarMode.Running,
            "compacting" => StatusBarMode.Compacting,
            "awaitingapproval" => StatusBarMode.AwaitingApproval,
            _ => StatusBarMode.Idle,
        };

    internal static AgentPhase ParseAgentPhase(string? raw) =>
        Normalize(raw ?? string.Empty) switch
        {
            "thinking" => AgentPhase.Thinking,
            "toolcall" => AgentPhase.ToolCall,
            "errored" => AgentPhase.Errored,
            "succeeded" => AgentPhase.Succeeded,
            _ => AgentPhase.Auto,
        };

    internal static string NormalizeStatusName(StatusBarMode mode) => mode switch
    {
        StatusBarMode.Running => "running",
        StatusBarMode.Compacting => "compacting",
        _ => "idle",
    };

    internal static string NormalizeStatusName(string raw) =>
        Normalize(raw) switch
        {
            "running" => "running",
            "compacting" => "compacting",
            "error" => "error",
            _ => "idle",
        };

    internal static ToastKind ParseToastKind(string? raw) =>
        Normalize(raw ?? string.Empty) switch
        {
            "success" => ToastKind.Success,
            "warning" => ToastKind.Warning,
            "error" => ToastKind.Error,
            _ => ToastKind.Info,
        };

    internal static MascotMode ParseMascot(string? raw) =>
        Normalize(raw ?? string.Empty) switch
        {
            "auto" => MascotMode.Auto,
            "footer" => MascotMode.Footer,
            "compact" => MascotMode.Compact,
            "panel" or "3d" => MascotMode.Panel,
            "kitty" => MascotMode.Kitty,
            _ => MascotMode.Off,
        };

    internal static bool IsNamedCanvasCandidate(string? raw) =>
        Normalize(raw ?? string.Empty) is "bosuncat" or "bosun" or "hermitshell" or "hermit";

    internal static bool IsNamedCanvasPack(MascotPack? pack) =>
        pack is { IsBuiltIn: false }
        && pack.Id is "bosun-cat" or "hermit-shell";

    internal static bool IsNamedStartupPack(string normalizedKey) =>
        normalizedKey is "portopus" or "octopus" or "beacon" or "beaconbuoy" or "buoy"
            or "bosuncat" or "bosun" or "hermitshell" or "hermit" or "seal" or "harborseal";

    private static readonly Dictionary<string, MascotVisualState> MascotStateAliases = new(StringComparer.Ordinal)
    {
        ["usertyping"] = MascotVisualState.Thinking,
        ["streaming"] = MascotVisualState.Thinking,
        ["toolread"] = MascotVisualState.Working,
        ["tooledit"] = MascotVisualState.Working,
        ["toolbash"] = MascotVisualState.Working,
        ["highcontext"] = MascotVisualState.Working,
        ["compacting"] = MascotVisualState.Working,
        ["cachejackpot"] = MascotVisualState.Success,
        ["cache"] = MascotVisualState.Success,
        ["restored"] = MascotVisualState.Success,
        ["undo"] = MascotVisualState.Idle,
        ["aborted"] = MascotVisualState.Error,
        ["abort"] = MascotVisualState.Error,
    };

    internal static bool TryParseMascotState(string raw, out MascotVisualState state)
    {
        if (MascotStateMap.TryParse(raw, out state))
            return true;

        if (MascotStateAliases.TryGetValue(Normalize(raw), out state))
            return true;

        state = MascotVisualState.Idle;
        return false;
    }

    internal static MascotQuipMode ParseQuips(string? raw) =>
        Normalize(raw ?? string.Empty) switch
        {
            "rumemes" => MascotQuipMode.RuMemes,
            "en" => MascotQuipMode.En,
            _ => MascotQuipMode.Off,
        };

    internal static SessionStatus ParseSubAgentStatus(UiDebugStep step)
    {
        if (step.Cancelled == true)
            return SessionStatus.Aborted;
        if (step.IsError == true)
            return SessionStatus.Error;
        return Normalize(step.Kind ?? string.Empty) switch
        {
            "error" or "failed" or "fail" => SessionStatus.Error,
            "aborted" or "abort" or "cancelled" or "canceled" => SessionStatus.Aborted,
            "idle" => SessionStatus.Idle,
            _ => SessionStatus.Done,
        };
    }

    internal static bool TryParseKey(string spec, out KeyEvent key, out string? error)
    {
        key = default;
        error = null;
        string trimmed = spec.Trim();
        if (trimmed.Length == 0)
        {
            error = "empty key spec";
            return false;
        }

        KeyModifiers modifiers = KeyModifiers.None;
        string token = trimmed;
        int plus = trimmed.LastIndexOf('+');
        if (plus > 0 && plus < trimmed.Length - 1)
        {
            token = trimmed[(plus + 1)..];
            string[] parts = trimmed[..plus].Split('+', StringSplitOptions.RemoveEmptyEntries);
            foreach (string part in parts)
            {
                switch (part.Trim().ToLowerInvariant())
                {
                    case "shift":
                        modifiers |= KeyModifiers.Shift;
                        break;
                    case "ctrl":
                    case "control":
                        modifiers |= KeyModifiers.Ctrl;
                        break;
                    case "alt":
                        modifiers |= KeyModifiers.Alt;
                        break;
                    case "meta":
                    case "cmd":
                    case "super":
                        modifiers |= KeyModifiers.Meta;
                        break;
                }
            }
        }

        string normalized = token.ToLowerInvariant();
        if (TryNamedKey(normalized, out KeyCode keyCode))
        {
            key = KeyEvent.Simple(keyCode, modifiers);
            return true;
        }

        if (normalized == "space")
        {
            key = KeyEvent.Char(new Rune(' '), modifiers);
            return true;
        }

        if (token.Length == 1)
        {
            key = KeyEvent.Char(new Rune(token[0]), modifiers);
            return true;
        }

        if (Rune.DecodeFromUtf16(token.AsSpan(), out Rune rune, out _) == System.Buffers.OperationStatus.Done
            && rune.Utf16SequenceLength == token.Length)
        {
            key = KeyEvent.Char(rune, modifiers);
            return true;
        }

        error = $"unknown key '{spec}'";
        return false;
    }

    private static bool TryNamedKey(string normalized, out KeyCode keyCode)
    {
        switch (normalized)
        {
            case "enter":
            case "return":
                keyCode = KeyCode.Enter;
                return true;
            case "tab":
                keyCode = KeyCode.Tab;
                return true;
            case "escape":
            case "esc":
                keyCode = KeyCode.Escape;
                return true;
            case "backspace":
                keyCode = KeyCode.Backspace;
                return true;
            case "delete":
            case "del":
                keyCode = KeyCode.Delete;
                return true;
            case "insert":
                keyCode = KeyCode.Insert;
                return true;
            case "up":
                keyCode = KeyCode.Up;
                return true;
            case "down":
                keyCode = KeyCode.Down;
                return true;
            case "left":
                keyCode = KeyCode.Left;
                return true;
            case "right":
                keyCode = KeyCode.Right;
                return true;
            case "home":
                keyCode = KeyCode.Home;
                return true;
            case "end":
                keyCode = KeyCode.End;
                return true;
            case "pageup":
            case "pgup":
                keyCode = KeyCode.PageUp;
                return true;
            case "pagedown":
            case "pgdn":
                keyCode = KeyCode.PageDown;
                return true;
            case "f1":
                keyCode = KeyCode.F1;
                return true;
            case "f2":
                keyCode = KeyCode.F2;
                return true;
            case "f3":
                keyCode = KeyCode.F3;
                return true;
            case "f4":
                keyCode = KeyCode.F4;
                return true;
            case "f5":
                keyCode = KeyCode.F5;
                return true;
            case "f6":
                keyCode = KeyCode.F6;
                return true;
            case "f7":
                keyCode = KeyCode.F7;
                return true;
            case "f8":
                keyCode = KeyCode.F8;
                return true;
            case "f9":
                keyCode = KeyCode.F9;
                return true;
            case "f10":
                keyCode = KeyCode.F10;
                return true;
            case "f11":
                keyCode = KeyCode.F11;
                return true;
            case "f12":
                keyCode = KeyCode.F12;
                return true;
            default:
                keyCode = default;
                return false;
        }
    }
}
