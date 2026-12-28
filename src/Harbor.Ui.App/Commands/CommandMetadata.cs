namespace Harbor.Ui.App.Commands;

/// <summary>Where a command is meaningful in the shell.</summary>
public enum CommandScope
{
    /// <summary>Composer/prompt-level command.</summary>
    Prompt,

    /// <summary>Session-level command.</summary>
    Session,

    /// <summary>Workspace-level command.</summary>
    Workspace,

    /// <summary>Application-level command.</summary>
    App,

    /// <summary>Project-level command.</summary>
    Project
}

/// <summary>Which command surface owns the command.</summary>
public enum CommandSurface
{
    /// <summary>The slash/<c>/</c> surface.</summary>
    Slash,

    /// <summary>The Ctrl+P command palette.</summary>
    Palette,

    /// <summary>Both surfaces (only with an explicit allowlist entry).</summary>
    Both
}

/// <summary>Which renderers can execute a command.</summary>
public enum CommandAvailability
{
    /// <summary>Runs in every renderer, including the plain/ANSI line fallback.</summary>
    Any,

    /// <summary>Runs only in the interactive CellForge REPL; plain/ANSI prints a pointer.</summary>
    InteractiveOnly
}
