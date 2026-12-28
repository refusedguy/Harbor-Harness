using Harbor.Abstractions.Extensions;

using Harbor.Tui.CellForge.Host;

namespace Harbor.Tui.CellForge.Host.Commands;

/// <summary><c>/skills</c>: refresh skill freshness or re-resolve stale skills.</summary>
internal sealed class SkillsCommand : ITuiCommand
{
    public async Task ExecuteAsync(TuiCommandContext ctx, CancellationToken ct)
    {
        Ensure.NotNull(ctx);
        var host = ctx.Host;
        string[] args = Arguments(ctx.RawInput);
        if (args.Length == 0)
        {
            WriteUsage(host);
            host.WakeUp();
            return;
        }

        string verb = args[0];
        if (verb.Equals("refresh", StringComparison.OrdinalIgnoreCase))
        {
            if (args.Length != 1)
            {
                WriteUsage(host);
                host.WakeUp();
                return;
            }

            IReadOnlyList<ReplSkillFreshnessEntry>? entries = host.Ports.Skills?.Refresh();
            if (entries is null)
            {
                host.Bridge.AppendSystemLine("Skill freshness: not available in this build.");
                host.WakeUp();
                return;
            }

            WriteSummary(host, entries);
            host.WakeUp();
            return;
        }

        if (!verb.Equals("update", StringComparison.OrdinalIgnoreCase))
        {
            WriteUsage(host);
            host.WakeUp();
            return;
        }

        IReplSkillsPort? skills = host.Ports.Skills;
        if (skills is null)
        {
            host.Bridge.AppendSystemLine("Skill freshness: not available in this build.");
            host.WakeUp();
            return;
        }

        string[] names = args.Length > 1 ? args[1..] : [];
        ReplSkillUpdateResult? report = await skills
            .UpdateAsync(names, ct)
            .ConfigureAwait(false);
        if (report is null)
        {
            host.Bridge.AppendSystemLine("Skill freshness: not available in this build.");
            host.WakeUp();
            return;
        }

        host.Bridge.AppendSystemLine(report.Outcome == ReplSkillUpdateOutcome.Failed
            ? $"Skills: update failed — {report.Message} (freshness unchanged; run /skills refresh to re-check)"
            : $"Skills: {report.Message}");

        if (report.Outcome == ReplSkillUpdateOutcome.Updated)
        {
            IReadOnlyList<ReplSkillFreshnessEntry>? entries = skills.Refresh();
            if (entries is not null)
            {
                WriteSummary(host, entries);
            }
        }

        host.WakeUp();
    }

    private static void WriteUsage(ITuiCommandSurface host)
    {
        host.Bridge.AppendSystemLine("Usage: /skills refresh — reseed skill freshness from skills-lock.json.");
        host.Bridge.AppendSystemLine("Usage: /skills update [name…] — re-resolve stale skills from their source (all stale when no names).");
    }

    private static void WriteSummary(ITuiCommandSurface host, IReadOnlyList<ReplSkillFreshnessEntry> entries)
    {
        int stale = 0;
        for (int i = 0; i < entries.Count; i++)
        {
            if (entries[i].IsStale)
            {
                stale++;
            }
        }

        host.Bridge.AppendSystemLine(stale == 0
            ? $"Skills: {entries.Count} up to date."
            : $"Skills: {entries.Count} checked, {stale} need attention.");
    }

    private static string[] Arguments(string? rawInput)
    {
        if (string.IsNullOrWhiteSpace(rawInput))
        {
            return [];
        }

        string[] parts = rawInput[1..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 1 ? parts[1..] : [];
    }
}
