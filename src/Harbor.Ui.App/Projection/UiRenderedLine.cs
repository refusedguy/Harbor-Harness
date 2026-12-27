using System.Collections.Immutable;
using Harbor.Abstractions.Models;

using Harbor.Ui.App.State;
namespace Harbor.Ui.App.Projection;

public sealed record UiRenderedLine(
    string Id,
    IReadOnlyList<StyledSpan> Spans,
    UiLineKind Kind,
    DateTime TimestampUtc);