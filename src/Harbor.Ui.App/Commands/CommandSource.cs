namespace Harbor.Ui.App.Commands;

/// <summary>
///     Where a slash command comes from (#2686 Q06). A command can be declared by
///     Harbor itself, contributed by a provider, surfaced from a skill, contributed
///     by a user, or registered by a plugin or MCP server. The value travels on
///     <see cref="SlashCommandDefinition" /> so every surface that advertises
///     commands (help screens, palettes, autocomplete) can say where a command came
///     from instead of showing one flat, source-less list.
/// </summary>
public enum CommandSource
{
    /// <summary>The command ships with Harbor.</summary>
    Builtin,

    /// <summary>The command is contributed by the active provider.</summary>
    Provider,

    /// <summary>The command is surfaced from an installed skill.</summary>
    Skill,

    /// <summary>The command is defined by the user.</summary>
    User,

    /// <summary>The command is registered by a plugin.</summary>
    Plugin,

    /// <summary>The command is exposed by an MCP server.</summary>
    Mcp
}

/// <summary>Display helpers for <see cref="CommandSource" />.</summary>
public static class CommandSourceLabels
{
    /// <summary>The lowercase label shown next to a command in help output.</summary>
    public static string Label(this CommandSource source) => source switch
    {
        CommandSource.Provider => "provider",
        CommandSource.Skill => "skill",
        CommandSource.User => "user",
        CommandSource.Plugin => "plugin",
        CommandSource.Mcp => "mcp",
        _ => "builtin"
    };
}
