namespace Harbor.Architecture.Tests;

/// <summary>One frozen Harbor-specific file and the exact top-level types it declares.</summary>
internal sealed record UiFrameworkDebtRow(string File, string[] Types, string Reason);

/// <summary>
///     Shrink-only ledger of Harbor-specific code still living in <c>src/Harbor.Ui.Framework*</c>.
///     Frozen from the tree on 2026-12-27 for ADR-088 Phase 0; rows may only be removed as the
///     migration moves or deletes the types. New Harbor-specific code fails the guard instead.
/// </summary>
internal static class UiFrameworkPollutionLedger
{
    internal static readonly UiFrameworkDebtRow[] Rows =
    [
        new("src/Harbor.Ui.Framework.Abstractions/Diagnostics/LogRow.cs", ["LogRow", "LogRowFormat"], "Generic log row still calls Harbor.Abstractions.Extensions.Ensure; drop the Domain-assembly helper edge (ADR-088 F7)."),
        new("src/Harbor.Ui.Framework.Abstractions/ToolCallState.cs", ["ToolCallState", "ToolCallStateExtensions"], "Harbor tool-call lifecycle vocabulary; kept in generic contracts for F1 and deferred to a later ADR-088 state slice."),
    ];
}
