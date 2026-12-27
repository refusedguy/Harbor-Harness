using System.Text;
using System.Text.Json;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Filesystem;
using Harbor.Abstractions.Git;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Sessions;
using Harbor.Application.Observability;
using Harbor.Application.Skills;
using Harbor.Ui.Framework.Diagnostics;

namespace Harbor.Ipc.Operations;

public sealed partial class HarborDaemonOperations
{
    private const int FileTreeMaxDepth = 3;

    /// <summary>Run one typed panel-data query against the daemon services.</summary>
    public Task<Result<PanelDataResult>> QueryPanelDataAsync(
        PanelDataQuery query,
        CancellationToken ct = default)
    {
        if (query.Limit <= 0)
        {
            return Task.FromResult(Result.Failure<PanelDataResult>(
                $"{HarborClientErrors.InvalidRequest}: limit must be greater than zero."));
        }

        return query.Kind switch
        {
            PanelDataKind.Diagnostics => BuildDiagnosticsAsync(query, ct),
            PanelDataKind.SessionUsage => BuildSessionUsageAsync(query, ct),
            PanelDataKind.Subagents => BuildSubagentsAsync(query, ct),
            PanelDataKind.LogsTail => Task.FromResult(BuildLogsTail(query, ct)),
            PanelDataKind.FileTree => BuildFileTreeAsync(query, ct),
            PanelDataKind.DirectoryListing => BuildDirectoryListingAsync(query, ct),
            PanelDataKind.GitStatus => BuildGitStatusAsync(query, ct),
            PanelDataKind.WorktreeList => BuildWorktreeListAsync(query, ct),
            PanelDataKind.TurnChanges => Task.FromResult(BuildTurnChanges(query, ct)),
            PanelDataKind.SkillFreshnessReport => BuildSkillFreshnessAsync(query, ct),
            _ => Task.FromResult(Result.Failure<PanelDataResult>(
                $"{HarborClientErrors.Unsupported}: panel data kind '{(int)query.Kind}' is not supported.")),
        };
    }

    private static string WriteJson(Action<Utf8JsonWriter> write)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            write(writer);
            writer.Flush();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static string UnsupportedKind(PanelDataKind kind, string reason) =>
        $"{HarborClientErrors.Unsupported}: panel data kind '{kind}' is not available: {reason}";

    private static PanelDataResult PanelResult(PanelDataKind kind, string json, string? cursor, bool truncated) =>
        new((int)kind, json, cursor, truncated);

    // ── Diagnostics ──────────────────────────────────────────────────────

    private Task<Result<PanelDataResult>> BuildDiagnosticsAsync(PanelDataQuery query, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (_diagnostics is not { } diagnostics)
        {
            return Task.FromResult(Result.Failure<PanelDataResult>(
                UnsupportedKind(query.Kind, "diagnostics service is not available in this host.")));
        }

        IReadOnlyList<DiagnosticIssue> snapshot = diagnostics.Snapshot;
        int take = Math.Min(query.Limit, snapshot.Count);
        bool truncated = snapshot.Count > take;
        string json = WriteJson(writer =>
        {
            writer.WriteStartObject();
            writer.WriteNumber("count", snapshot.Count);
            writer.WriteStartArray("issues");
            for (int i = 0; i < take; i++)
            {
                DiagnosticIssue issue = snapshot[i];
                writer.WriteStartObject();
                writer.WriteString(
                    "source",
                    issue.Source == DiagnosticIssueSource.LanguageServer ? "language_server" : "tool_output");
                writer.WriteString("severity", SeverityName(issue.Severity));
                writer.WriteString("producer", issue.Producer);
                if (issue.FilePath is null)
                {
                    writer.WriteNull("filePath");
                }
                else
                {
                    writer.WriteString("filePath", issue.FilePath);
                }

                writer.WriteNumber("line", issue.Line);
                writer.WriteString("message", issue.Message);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        });

        return Task.FromResult(Result.Success(PanelResult(query.Kind, json, null, truncated)));
    }

    private static string SeverityName(DiagnosticIssueSeverity severity) => severity switch
    {
        DiagnosticIssueSeverity.Error => "error",
        DiagnosticIssueSeverity.Warning => "warning",
        DiagnosticIssueSeverity.Information => "information",
        _ => "hint",
    };

    // ── Session usage ────────────────────────────────────────────────────

    private async Task<Result<PanelDataResult>> BuildSessionUsageAsync(PanelDataQuery query, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(query.SessionId))
        {
            return Result.Failure<PanelDataResult>(
                $"{HarborClientErrors.InvalidRequest}: sessionId is required for session usage.");
        }

        Result<Session> sessionResult = await _sessions.GetAsync(query.SessionId, ct).ConfigureAwait(false);
        return await sessionResult.Bind(async session =>
        {
            Result<SessionMetadata> stats = await _sessions.GetStatsAsync(session.Id, ct).ConfigureAwait(false);
            return stats.Map(metadata => PanelResult(query.Kind, WriteJson(writer =>
            {
                writer.WriteStartObject();
                writer.WriteString("sessionId", session.Id);
                writer.WriteString("title", session.Title);
                writer.WriteString("directory", session.Directory);
                writer.WriteString("agent", session.Agent);
                writer.WriteString("providerId", session.ProviderId);
                writer.WriteString("model", session.Model);
                writer.WritePropertyName("metadata");
                writer.WriteStartObject();
                writer.WriteNumber("cost", metadata.Cost);
                writer.WriteNumber("tokensInput", metadata.TokensInput);
                writer.WriteNumber("tokensOutput", metadata.TokensOutput);
                writer.WriteNumber("tokensReasoning", metadata.TokensReasoning);
                writer.WriteNumber("tokensCacheRead", metadata.TokensCacheRead);
                writer.WriteNumber("tokensCacheWrite", metadata.TokensCacheWrite);
                writer.WriteNumber("messageCount", metadata.MessageCount);
                if (metadata.TimeCompacting is { } compacting)
                {
                    writer.WriteNumber("timeCompactingMs", compacting.TotalMilliseconds);
                }
                else
                {
                    writer.WriteNull("timeCompactingMs");
                }

                writer.WriteBoolean("isCostKnown", metadata.IsCostKnown);
                writer.WriteEndObject();
                writer.WriteNumber(
                    "totalTokens",
                    (long)metadata.TokensInput + metadata.TokensOutput + metadata.TokensReasoning
                    + metadata.TokensCacheRead + metadata.TokensCacheWrite);
                writer.WriteEndObject();
            }), null, false));
        }).ConfigureAwait(false);
    }

    // ── Subagents ────────────────────────────────────────────────────────

    private async Task<Result<PanelDataResult>> BuildSubagentsAsync(PanelDataQuery query, CancellationToken ct)
    {
        Result<IReadOnlyList<Session>> listed = await _sessions.ListAsync(null, ct).ConfigureAwait(false);
        return listed.Map(sessions =>
        {
            var matched = new List<Session>();
            for (int i = 0; i < sessions.Count; i++)
            {
                Session session = sessions[i];
                bool isChild = string.IsNullOrWhiteSpace(query.SessionId)
                    ? session.IsSubagent()
                    : string.Equals(session.ParentSessionId, query.SessionId, StringComparison.Ordinal);
                if (isChild)
                {
                    matched.Add(session);
                }
            }

            matched.Sort(static (left, right) =>
            {
                int byTime = right.UpdatedAt.ToUniversalTime().Ticks.CompareTo(left.UpdatedAt.ToUniversalTime().Ticks);
                return byTime != 0 ? byTime : string.CompareOrdinal(right.Id, left.Id);
            });

            int take = Math.Min(query.Limit, matched.Count);
            bool truncated = matched.Count > take;
            string json = WriteJson(writer =>
            {
                writer.WriteStartObject();
                writer.WriteNumber("count", matched.Count);
                writer.WriteStartArray("subagents");
                for (int i = 0; i < take; i++)
                {
                    Session session = matched[i];
                    writer.WriteStartObject();
                    writer.WriteString("sessionId", session.Id);
                    if (session.ParentSessionId is null)
                    {
                        writer.WriteNull("parentSessionId");
                    }
                    else
                    {
                        writer.WriteString("parentSessionId", session.ParentSessionId);
                    }

                    writer.WriteString("title", session.Title);
                    writer.WriteString("agent", session.Agent);
                    writer.WriteString("providerId", session.ProviderId);
                    writer.WriteString("model", session.Model);
                    writer.WriteString("status", session.Status.ToString().ToLowerInvariant());
                    writer.WriteString("updatedAt", session.UpdatedAt.ToString("O", System.Globalization.CultureInfo.InvariantCulture));
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
            });

            return PanelResult(query.Kind, json, null, truncated);
        });
    }

    // ── Logs tail ────────────────────────────────────────────────────────

    private Result<PanelDataResult> BuildLogsTail(PanelDataQuery query, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (_logPanel is not { } panel)
        {
            return Result.Failure<PanelDataResult>(
                UnsupportedKind(query.Kind, "logs panel is not registered in this host."));
        }

        IReadOnlyList<DiagnosticEntry> entries = panel.GetRecent(query.Limit);
        bool truncated = entries.Count >= query.Limit;
        string json = WriteJson(writer =>
        {
            writer.WriteStartObject();
            writer.WriteStartArray("entries");
            for (int i = 0; i < entries.Count; i++)
            {
                DiagnosticEntry entry = entries[i];
                writer.WriteStartObject();
                writer.WriteString("timestamp", entry.Timestamp.ToString("O", System.Globalization.CultureInfo.InvariantCulture));
                writer.WriteString("level", entry.Level.ToString().ToLowerInvariant());
                writer.WriteString("category", entry.Category);
                writer.WriteString("message", entry.Message);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        });

        return Result.Success(PanelResult(query.Kind, json, null, truncated));
    }

    // ── Filesystem ───────────────────────────────────────────────────────

    private async Task<Result<string>> ResolveDirectoryAsync(PanelDataQuery query, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(query.Path))
        {
            return Result.Success(query.Path);
        }

        if (!string.IsNullOrWhiteSpace(query.SessionId))
        {
            Result<Session> session = await _sessions.GetAsync(query.SessionId, ct).ConfigureAwait(false);
            return session.Map(value => value.Directory);
        }

        return Result.Success(Environment.CurrentDirectory);
    }

    private async Task<Result<PanelDataResult>> BuildFileTreeAsync(PanelDataQuery query, CancellationToken ct)
    {
        Result<string> dirResult = await ResolveDirectoryAsync(query, ct).ConfigureAwait(false);
        return await dirResult.Bind(async directory =>
        {
            var budget = new[] { query.Limit };
            var truncated = new[] { false };
            Result<List<TreeEntry>> treeResult = await LoadTreeLevelAsync(
                directory, 0, FileTreeMaxDepth, budget, truncated, ct).ConfigureAwait(false);
            return treeResult.Map(tree =>
            {
                string json = WriteJson(writer =>
                {
                    writer.WriteStartObject();
                    writer.WriteString("root", directory);
                    writer.WriteStartArray("entries");
                    WriteTreeEntries(writer, tree);
                    writer.WriteEndArray();
                    writer.WriteBoolean("truncated", truncated[0]);
                    writer.WriteEndObject();
                });
                return PanelResult(query.Kind, json, null, truncated[0]);
            });
        }).ConfigureAwait(false);
    }

    private async Task<Result<List<TreeEntry>>> LoadTreeLevelAsync(
        string directory,
        int depth,
        int maxDepth,
        int[] budget,
        bool[] truncated,
        CancellationToken ct)
    {
        Result<DirectoryListing> listed = await _directoryLister.ListAsync(directory, ct).ConfigureAwait(false);
        return await listed.Bind(async listing =>
        {
            if (listing.Truncated)
            {
                truncated[0] = true;
            }

            var entries = new List<TreeEntry>();
            for (int i = 0; i < listing.Entries.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                if (budget[0] <= 0)
                {
                    truncated[0] = true;
                    break;
                }

                DirectoryEntry entry = listing.Entries[i];
                if (entry.IsDirectory && _fileTreePolicy.IsIgnoredDirectory(entry.Name))
                {
                    continue;
                }

                budget[0]--;
                if (entry.IsDirectory && depth < maxDepth)
                {
                    Result<List<TreeEntry>> childResult = await LoadTreeLevelAsync(
                        entry.FullPath, depth + 1, maxDepth, budget, truncated, ct).ConfigureAwait(false);
                    if (childResult.IsFailure)
                    {
                        return childResult.ConvertFailure<List<TreeEntry>>();
                    }

                    List<TreeEntry> children = childResult.Match(
                        value => value,
                        _ => new List<TreeEntry>());
                    entries.Add(new TreeEntry(
                        entry.Name,
                        entry.FullPath,
                        IsDirectory: true,
                        Icon: "folder",
                        Children: children));
                }
                else
                {
                    entries.Add(new TreeEntry(
                        entry.Name,
                        entry.FullPath,
                        entry.IsDirectory,
                        Icon: entry.IsDirectory ? "folder" : _fileTreePolicy.IconFor(entry.Name),
                        Children: null));
                }
            }

            return Result.Success(entries);
        }).ConfigureAwait(false);
    }

    private static void WriteTreeEntries(Utf8JsonWriter writer, List<TreeEntry> entries)
    {
        for (int i = 0; i < entries.Count; i++)
        {
            TreeEntry entry = entries[i];
            writer.WriteStartObject();
            writer.WriteString("name", entry.Name);
            writer.WriteString("path", entry.Path);
            writer.WriteString("type", entry.IsDirectory ? "directory" : "file");
            writer.WriteString("icon", entry.Icon);
            if (entry.Children is not null)
            {
                writer.WriteStartArray("children");
                WriteTreeEntries(writer, entry.Children);
                writer.WriteEndArray();
            }

            writer.WriteEndObject();
        }
    }

    private async Task<Result<PanelDataResult>> BuildDirectoryListingAsync(PanelDataQuery query, CancellationToken ct)
    {
        Result<string> dirResult = await ResolveDirectoryAsync(query, ct).ConfigureAwait(false);
        return await dirResult.Bind(async directory =>
        {
            Result<DirectoryListing> listed = await _directoryLister.ListAsync(directory, ct).ConfigureAwait(false);
            return listed.Map(listing =>
            {
                int take = Math.Min(query.Limit, listing.Entries.Count);
                bool truncated = listing.Truncated || listing.Entries.Count > take;
                string json = WriteJson(writer =>
                {
                    writer.WriteStartObject();
                    writer.WriteString("directory", listing.Directory);
                    writer.WriteBoolean("truncated", truncated);
                    writer.WriteNumber("totalCount", listing.TotalCount);
                    writer.WriteStartArray("entries");
                    for (int i = 0; i < take; i++)
                    {
                        DirectoryEntry entry = listing.Entries[i];
                        writer.WriteStartObject();
                        writer.WriteString("name", entry.Name);
                        writer.WriteString("path", entry.FullPath);
                        writer.WriteBoolean("isDirectory", entry.IsDirectory);
                        writer.WriteBoolean("isHidden", entry.IsHidden);
                        writer.WriteEndObject();
                    }

                    writer.WriteEndArray();
                    writer.WriteEndObject();
                });
                return PanelResult(query.Kind, json, null, truncated);
            });
        }).ConfigureAwait(false);
    }

    // ── Git / worktrees ──────────────────────────────────────────────────

    private async Task<Result<PanelDataResult>> BuildGitStatusAsync(PanelDataQuery query, CancellationToken ct)
    {
        Result<string> dirResult = await ResolveDirectoryAsync(query, ct).ConfigureAwait(false);
        return dirResult.Bind(directory =>
        {
            GitWorkspaceStatus status = _git.GetStatus(directory, ct);
            string json = WriteJson(writer =>
            {
                writer.WriteStartObject();
                writer.WriteString("directory", directory);
                if (status.Branch is null)
                {
                    writer.WriteNull("branch");
                }
                else
                {
                    writer.WriteString("branch", status.Branch);
                }

                writer.WriteBoolean("isDirty", status.IsDirty);
                writer.WriteNumber("dirtyFileCount", status.DirtyFileCount);
                if (status.LastCommitRelative is null)
                {
                    writer.WriteNull("lastCommitRelative");
                }
                else
                {
                    writer.WriteString("lastCommitRelative", status.LastCommitRelative);
                }

                writer.WriteEndObject();
            });
            return Result.Success(PanelResult(query.Kind, json, null, false));
        });
    }

    private async Task<Result<PanelDataResult>> BuildWorktreeListAsync(PanelDataQuery query, CancellationToken ct)
    {
        Result<string> dirResult = await ResolveDirectoryAsync(query, ct).ConfigureAwait(false);
        return dirResult.Bind(directory =>
        {
            IReadOnlyList<GitWorktreeInfo> worktrees = _git.ListWorktrees(directory, ct);
            int take = Math.Min(query.Limit, worktrees.Count);
            bool truncated = worktrees.Count > take;
            string json = WriteJson(writer =>
            {
                writer.WriteStartObject();
                writer.WriteStartArray("worktrees");
                for (int i = 0; i < take; i++)
                {
                    GitWorktreeInfo info = worktrees[i];
                    writer.WriteStartObject();
                    writer.WriteString("path", info.Path);
                    if (info.Branch is null)
                    {
                        writer.WriteNull("branch");
                    }
                    else
                    {
                        writer.WriteString("branch", info.Branch);
                    }

                    writer.WriteBoolean("isBare", info.IsBare);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
            });
            return Result.Success(PanelResult(query.Kind, json, null, truncated));
        });
    }

    // ── Turn changes ─────────────────────────────────────────────────────

    private Result<PanelDataResult> BuildTurnChanges(PanelDataQuery query, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (_turnChanges is not { } oracle)
        {
            return Result.Failure<PanelDataResult>(
                UnsupportedKind(query.Kind, "turn-change oracle is not available in this host."));
        }

        var matched = new List<TurnChangeReport>();
        IReadOnlyList<TurnChangeReport> reports = oracle.Reports;
        for (int i = 0; i < reports.Count; i++)
        {
            TurnChangeReport report = reports[i];
            if (!string.IsNullOrWhiteSpace(query.SessionId)
                && !string.Equals(report.SessionId, query.SessionId, StringComparison.Ordinal))
            {
                continue;
            }

            matched.Add(report);
        }

        int skip = Math.Max(0, matched.Count - query.Limit);
        bool truncated = skip > 0;
        string json = WriteJson(writer =>
        {
            writer.WriteStartObject();
            writer.WriteNumber("count", matched.Count);
            writer.WriteStartArray("reports");
            for (int i = skip; i < matched.Count; i++)
            {
                TurnChangeReport report = matched[i];
                writer.WriteStartObject();
                writer.WriteNumber("sequence", report.Sequence);
                writer.WriteNumber("turnIndex", report.TurnIndex);
                if (report.SessionId is null)
                {
                    writer.WriteNull("sessionId");
                }
                else
                {
                    writer.WriteString("sessionId", report.SessionId);
                }

                writer.WriteBoolean("isComplete", report.IsComplete);
                writer.WriteStartArray("files");
                for (int f = 0; f < report.Files.Count; f++)
                {
                    WorkspaceChange change = report.Files[f];
                    writer.WriteStartObject();
                    writer.WriteString("path", change.Path);
                    writer.WriteString("kind", change.Kind.ToString().ToLowerInvariant());
                    writer.WriteString("toolName", change.ToolName);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
                writer.WriteStartArray("unobservedTools");
                for (int t = 0; t < report.UnobservedTools.Count; t++)
                {
                    writer.WriteStringValue(report.UnobservedTools[t]);
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        });

        return Result.Success(PanelResult(query.Kind, json, null, truncated));
    }

    // ── Skill freshness ──────────────────────────────────────────────────

    private async Task<Result<PanelDataResult>> BuildSkillFreshnessAsync(PanelDataQuery query, CancellationToken ct)
    {
        Result<string> dirResult = await ResolveDirectoryAsync(query, ct).ConfigureAwait(false);
        return dirResult.Bind(directory =>
        {
            string projectSkills = Path.Combine(directory, ".harbor", "skills");
            string globalSkills = Path.Combine(HarborPaths.GetHarborHome(), "skills");
            string lockPath = Path.Combine(directory, "skills-lock.json");
            IReadOnlyList<SkillFreshnessSnapshot> snapshots =
                SkillFreshnessSeeder.Seed(projectSkills, globalSkills, lockPath);
            int take = Math.Min(query.Limit, snapshots.Count);
            bool truncated = snapshots.Count > take;
            string json = WriteJson(writer =>
            {
                writer.WriteStartObject();
                writer.WriteString("directory", directory);
                writer.WriteStartArray("entries");
                for (int i = 0; i < take; i++)
                {
                    SkillFreshnessSnapshot snapshot = snapshots[i];
                    writer.WriteStartObject();
                    writer.WriteString("name", snapshot.Name);
                    if (snapshot.InstalledHash is null)
                    {
                        writer.WriteNull("installedHash");
                    }
                    else
                    {
                        writer.WriteString("installedHash", snapshot.InstalledHash);
                    }

                    if (snapshot.LockedHash is null)
                    {
                        writer.WriteNull("lockedHash");
                    }
                    else
                    {
                        writer.WriteString("lockedHash", snapshot.LockedHash);
                    }

                    writer.WriteString("status", SkillStatus(snapshot.InstalledHash, snapshot.LockedHash));
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
            });
            return Result.Success(PanelResult(query.Kind, json, null, truncated));
        });
    }

    private static string SkillStatus(string? installedHash, string? lockedHash) =>
        string.IsNullOrWhiteSpace(installedHash) ? "missing"
        : string.IsNullOrWhiteSpace(lockedHash) ? "untracked"
        : string.Equals(installedHash.Trim(), lockedHash.Trim(), StringComparison.OrdinalIgnoreCase)
            ? "current"
            : "changed";

    private sealed record TreeEntry(
        string Name,
        string Path,
        bool IsDirectory,
        string Icon,
        List<TreeEntry>? Children);
}
