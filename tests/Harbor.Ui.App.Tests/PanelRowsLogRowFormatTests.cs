using Harbor.Ui.App.Projection;
using Harbor.Ui.Framework.Diagnostics;
using Microsoft.Extensions.Logging;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;

namespace Harbor.Ui.App.Tests;

/// <summary>
///     End-to-end checks that the Harbor logs panel producer emits rows the
///     generic rule-based <see cref="LogRowFormat" /> parser reads back.
/// </summary>
public sealed class PanelRowsLogRowFormatTests
{
    [Test]
    public async Task PanelRows_ProduceRowsTheParserReadsBack_AtEveryLevel()
    {
        const string Category = "Harbor.Ui.App.Projection";
        const string Message = "hello from the diagnostics panel";
        var problems = new List<string>();

        foreach (LogLevel level in Enum.GetValues<LogLevel>())
        {
            var entry = new DiagnosticEntry(
                new DateTimeOffset(2026, 9, 29, 12, 0, 0, TimeSpan.Zero),
                level,
                Category,
                Message);

            List<string> rows = PanelRows.LogRows([entry], width: 120, height: 8);

            // rows[0] is the header, rows[1] the separator, rows[2] the entry.
            string row = rows[2];

            if (!LogRowFormat.TryParse(row, out LogRow? parsed))
            {
                problems.Add($"{level} — PanelRows produced an unreadable row: '{row}'");
                continue;
            }

            if (parsed.Level != level)
            {
                problems.Add($"{level} — PanelRows row read back as {parsed.Level}");
            }

            // ShortenCategory reduces the category to its leaf name.
            if (parsed.Category != "Projection")
            {
                problems.Add($"{level} — category '{parsed.Category}' != 'Projection'");
            }

            if (parsed.Message != Message)
            {
                problems.Add($"{level} — message '{parsed.Message}' != '{Message}'");
            }

            if (!row.Contains(LogLevelTag.For(level), StringComparison.Ordinal))
            {
                problems.Add($"{level} — the row does not carry its own mnemonic: '{row}'");
            }
        }

        await Assert.That(problems).IsEmpty()
            .Because("PanelRows.LogRows is the canonical producer of the panel row, and a producer "
                   + "whose rows nobody can parse is exactly the drift #563 was filed about. "
                   + string.Join("\n", problems));
    }

    [Test]
    public async Task PanelRows_ClippedRows_StayInsideTheViewport_AtEveryWidth()
    {
        var entry = new DiagnosticEntry(
            new DateTimeOffset(2026, 9, 29, 12, 0, 0, TimeSpan.Zero),
            LogLevel.Information,
            "Harbor.Ui.App.Projection",
            new string('x', 400));

        foreach (int width in new[] { 20, 32, 48, 64, 80, 120, 200 })
        {
            IReadOnlyList<string> rows = PanelText.Clip(
                PanelRows.LogRows([entry], width, height: 8), width, height: 8);

            foreach (string row in rows)
            {
                await Assert.That(row.Length).IsLessThanOrEqualTo(width)
                    .Because($"at width {width} a painted row must not overflow, or the panel wraps "
                           + "a line the reader would then have to re-parse mid-row");
            }
        }
    }
}
