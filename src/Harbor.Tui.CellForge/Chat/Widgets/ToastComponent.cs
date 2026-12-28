using System.Collections.Immutable;
using System.Text;
using Harbor.Tui.CellForge.Layout;
using Harbor.Ui.App.Overlays;
using Harbor.Ui.Framework.Services;

namespace Harbor.Tui.CellForge.Widgets;

internal enum ToastAction : byte
{
    None = 0,
}

internal readonly record struct ToastProps(ImmutableArray<ToastNotification> Active);

/// <summary>Pure strip layout for the toast overlay: row fills, accent strip and truncated rows.</summary>
internal sealed class ToastComponent : CellComponent<ToastProps, ToastAction>
{
    public override CellLayout<ToastAction> Build(in ToastProps props, int width)
    {
        int totalW = Math.Max(1, width);
        int count = Math.Min(props.Active.Length, ToastUiState.MaxVisible);
        var card = new CellCard<ToastAction>(totalW);
        for (int i = 0; i < count; i++)
        {
            ToastNotification toast = props.Active[i];
            var accentColor = toast.Kind switch
            {
                ToastKind.Success => ChatPalette.Success,
                ToastKind.Warning => ChatPalette.Warning,
                ToastKind.Error => ChatPalette.Error,
                _ => ChatPalette.Accent,
            };
            var accentStyle = new CellStyle(accentColor, ChatPalette.Panel);
            var fillStyle = new CellStyle(ChatPalette.Text, ChatPalette.Panel);
            var textStyle = new CellStyle(ChatPalette.Accent, ChatPalette.Panel);

            card.Fill(0, i, totalW, 1, new Rune(' '), fillStyle);
            card.Fill(0, i, Math.Min(ToastOverlay.AccentWidth, totalW), 1, new Rune('█'), accentStyle);

            int textX = ToastOverlay.AccentWidth;
            int textW = totalW - textX;
            string row = BuildRow(toast, textW);
            if (row.Length > 0)
            {
                card.TextAt(row, textStyle, textX, i, truncate: false);
            }
        }

        return card.Build(height: count);
    }

    private static string BuildRow(ToastNotification toast, int textW)
    {
        int full = 2 + toast.Message.Length;
        bool ellipsis = full > textW;
        int take = ellipsis ? Math.Max(0, textW - 1) : full;
        var chars = new char[Math.Max(0, take) + 1];
        int len = 0;
        if (take > 0)
        {
            chars[len++] = ToastPresentations.Glyph(toast.Kind);
        }

        if (take > 1)
        {
            chars[len++] = ' ';
        }

        int message = Math.Min(Math.Max(0, take - 2), toast.Message.Length);
        if (message > 0)
        {
            toast.Message.AsSpan(0, message).CopyTo(chars.AsSpan(len));
            len += message;
        }

        if (ellipsis)
        {
            chars[len++] = '…';
        }

        return len == 0 ? string.Empty : new string(chars, 0, len);
    }
}
