namespace Harbor.Architecture.Tests;

/// <summary>One frozen Harbor-specific file and the exact top-level types it declares.</summary>
internal sealed record UiFrameworkDebtRow(string File, string[] Types, string Reason);

/// <summary>
///     Shrink-only ledger of Harbor-specific code still living in <c>src/Harbor.Ui.Framework*</c>.
///     ADR-088 F7 retired the last two rows (the diagnostics log row now uses the BCL guard and
///     the tool-call lifecycle vocabulary moved to <c>Harbor.Ui.App.State</c>). The ledger stays
///     empty: any Harbor-specific code in the generic framework fails the guard.
/// </summary>
internal static class UiFrameworkPollutionLedger
{
    internal static readonly UiFrameworkDebtRow[] Rows = [];
}
