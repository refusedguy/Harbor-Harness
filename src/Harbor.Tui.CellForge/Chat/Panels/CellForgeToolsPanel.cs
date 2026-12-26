using Harbor.Ui.Framework.Panels;
using Harbor.Ui.Framework.Projection;
using Harbor.Ui.Framework.State;

namespace Harbor.Tui.CellForge.Panels;

/// <summary>
///     Cell-native tools panel: the structured tool-call snapshots the reducer
///     publishes in <see cref="ChatDomainState.ToolCalls" />. Read-only.
/// </summary>
public sealed class CellForgeToolsPanel : CellForgePanelBase
{
    /// <inheritdoc />
    public override string Id => "tools";

    /// <inheritdoc />
    public override string Title => "Tools";

    /// <inheritdoc />
    public override TuiPanelPlacement DefaultPlacement => TuiPanelPlacement.Bottom;

    /// <inheritdoc />
    public override int DefaultSize => 10;

    /// <inheritdoc />
    public override object? Build(PanelContext ctx)
    {
        Harbor.Abstractions.Extensions.Ensure.NotNull(ctx);
        var calls = ctx.State.Chat.ToolCalls;
        var rows = new List<string>(Math.Max(4, calls.Length + 3))
        {
            $"Tools ({calls.Length})",
            PanelText.Separator,
        };

        if (calls.Length == 0)
        {
            rows.Add("No tool calls yet.");
            rows.Add("Tool activity appears here as the agent runs.");
            return PanelText.Clip(rows, ctx.Width, ctx.Height);
        }

        int reserved = rows.Count;
        int maxItems = Math.Max(0, ctx.Height - reserved);
        int start = Math.Max(0, calls.Length - maxItems);
        for (int i = start; i < calls.Length; i++)
        {
            ToolCallSnapshot call = calls[i];
            string args = string.IsNullOrWhiteSpace(call.ArgsPreview)
                ? string.Empty
                : "  " + call.ArgsPreview;
            rows.Add($"{call.Glyph} {call.ToolName}  {call.Status}{args}");
        }

        return PanelText.Clip(rows, ctx.Width, ctx.Height);
    }
}
