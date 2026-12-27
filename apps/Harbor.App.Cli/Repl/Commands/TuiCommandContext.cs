namespace Harbor.App.Cli.Repl.Commands;

/// <summary>Context passed to every TUI-adapter command: adapter surface + raw id/input.</summary>
internal sealed record TuiCommandContext(ITuiCommandSurface Host, string RawId, string? RawInput = null);
