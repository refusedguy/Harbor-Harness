using System.Diagnostics;
using Harbor.Ui.Framework.Projection;
namespace Harbor.Ui.App.Projection;

[DebuggerDisplay("{Text,nq}")]
public readonly record struct StyledSpan(
    string Text,
    RgbColor? Foreground,
    RgbColor? Background,
    bool Bold,
    bool Italic,
    bool Underline,
    bool Dim,
    UiSpanStyle? Style);

// RgbColor moved to the standalone Harbor.DesignSystem package; the
// namespace is preserved so all consumers resolve it unchanged.