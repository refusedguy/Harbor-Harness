namespace Harbor.Tui.CellForge.Host;

/// <summary>Shared constants for the TUI host and its composition root.</summary>
internal static class ReplHostConstants
{
    /// <summary>Placeholder session id used only while the first attach connects.</summary>
    internal const string PlaceholderSessionId = "connecting";

    internal const string FallbackProvider = "kilocode";

    internal const string FallbackModel = "kilocode/tencent/hy3:free";
}
