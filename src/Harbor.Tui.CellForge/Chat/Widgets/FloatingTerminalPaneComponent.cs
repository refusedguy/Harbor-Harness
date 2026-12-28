using Harbor.Tui.CellForge.Layout;
using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Widgets;

internal enum FloatingTerminalPaneAction : byte
{
    None = 0,
}

internal readonly record struct FloatingTerminalPaneProps(
    FloatingTerminalSession Session,
    int Revision,
    int Height);

/// <summary>Pure layout for the floating terminal pane interior.</summary>
internal sealed class FloatingTerminalPaneComponent
    : CellComponent<FloatingTerminalPaneProps, FloatingTerminalPaneAction>
{
    internal const string Header = " Floating terminal  [ctrl+x t detach] ";

    public override CellLayout<FloatingTerminalPaneAction> Build(in FloatingTerminalPaneProps props, int width)
    {
        int w = Math.Max(1, width);
        int height = Math.Max(1, props.Height);
        var card = new CellCard<FloatingTerminalPaneAction>(w);
        int innerW = Math.Max(0, w - 2);
        if (innerW > 0)
        {
            card.TextAt(
                UnicodeTruncation.Truncate(Header, innerW, UnicodeTruncation.Ellipsis),
                CellStyle.Plain,
                1,
                0,
                truncate: false);

            IReadOnlyList<string> lines = props.Session.Lines;
            int bodyRows = Math.Max(0, height - 2);
            for (int row = 0; row < bodyRows; row++)
            {
                int index = lines.Count - bodyRows + row;
                if (index < 0 || index >= lines.Count)
                {
                    continue;
                }

                string line = lines[index];
                if (line.Length > innerW)
                {
                    line = line[^innerW..];
                }

                card.TextAt(line, CellStyle.Plain, 1, 1 + row, truncate: false);
            }
        }

        return card.Build(height: height);
    }
}
