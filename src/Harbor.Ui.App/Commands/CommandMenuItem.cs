namespace Harbor.Ui.App.Commands;

/// <summary>
///     Renderer-neutral menu row passed from an app command to a host menu port
///     (ADR-088 S5). The adapter maps it onto its palette/picker primitive.
/// </summary>
public sealed record CommandMenuItem(
    string Id,
    string Title,
    string Detail = "",
    string Shortcut = "",
    string Group = "");
