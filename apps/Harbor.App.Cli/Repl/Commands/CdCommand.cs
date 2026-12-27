using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Extensions;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Sessions;
using Harbor.Tui.CellForge.Widgets;

namespace Harbor.App.Cli.Repl.Commands;

/// <summary>
///     Change the active session's working directory: validate the path, update
///     the session's directory and project id (persisted when a store is wired),
///     and refresh the sidebar.
/// </summary>
internal sealed class CdCommand : IReplCommand
{
    public string Id => "cd";
    public IReadOnlyList<string> Aliases => [];
    public string Title => "Change Directory";
    public string Description => "change the session working directory";
    public string Group => "Sessions";

    public Task ExecuteAsync(ReplCommandContext ctx, CancellationToken ct)
    {
        Ensure.NotNull(ctx);
        var host = ctx.Host;
        if (RejectIfBusy(host))
        {
            return Task.CompletedTask;
        }

        string? requested = ExtractPath(ctx.RawInput);
        if (string.IsNullOrWhiteSpace(requested))
        {
            host.Palette.Model.Hide();
            host.Palette.Model.PushFrame(new PaletteFrame(
                "Change Directory",
                "cd",
                [],
                IsInput: true,
                InputPlaceholder: "path to directory...",
                OnInputSubmitAsync: (value, frameCt) => ChangeDirectoryAsync(host, value, frameCt)));
            host.WakeUp();
            return Task.CompletedTask;
        }

        return ChangeDirectoryAsync(host, requested, ct);
    }

    private static bool RejectIfBusy(IReplHost host)
    {
        if (!host.Agent.IsRunning())
        {
            return false;
        }

        host.Bridge.AppendSystemLine("⚠ Agent is busy — wait for completion or press Esc / Ctrl+C to abort.");
        host.WakeUp();
        return true;
    }

    private static async Task ChangeDirectoryAsync(IReplHost host, string? requested, CancellationToken ct)
    {
        host.Palette.Model.Hide();
        if (RejectIfBusy(host))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(requested))
        {
            host.Bridge.AppendSystemLine("usage: /cd <path>");
            host.WakeUp();
            return;
        }

        string baseDirectory = string.IsNullOrWhiteSpace(host.SessionModel.Directory)
            ? Environment.CurrentDirectory
            : host.SessionModel.Directory;
        if (!TryResolveDirectory(baseDirectory, requested, out string fullPath, out string error))
        {
            host.Bridge.AppendSystemLine($"! {error}");
            host.WakeUp();
            return;
        }

        Session updated = host.SessionModel with
        {
            Directory = fullPath,
            ProjectId = Session.ProjectIdFor(fullPath),
        };

        if (host.SessionStore is { } store)
        {
            var saved = await store.UpdateAsync(updated, ct).ConfigureAwait(false);
            if (saved.IsFailure)
            {
                host.Bridge.AppendSystemLine($"! could not update session directory: {saved.Error}");
                host.WakeUp();
                return;
            }
        }

        host.SessionModel = updated;
        var agentDef = host.AgentRegistry.GetAgent(AgentName.Create(updated.Agent));
        if (agentDef.IsSuccess)
        {
            host.Agent.Initialize(updated, agentDef.Value);
        }
        else
        {
            host.Bridge.AppendSystemLine($"! agent unavailable: {agentDef.Error}");
            host.WakeUp();
            return;
        }

        if (host is CellForgeReplRunner runner)
        {
            runner.ScreenSession.WorkingDirectory.Set(fullPath);
            await runner.Sessions.RefreshSidebarAsync(updated, null, ct).ConfigureAwait(false);
        }
        else if (host.Screen.Sidebar is { } sidebar)
        {
            sidebar.State = sidebar.State with
            {
                SessionTitle = updated.Title,
                SessionId = updated.Id,
                Model = $"{updated.ProviderId}/{updated.Model}",
                Agent = updated.Agent,
            };
        }

        host.Bridge.AppendSystemLine($"✓ cwd → {fullPath}");
        host.WakeUp();
    }

    internal static string? ExtractPath(string? rawInput)
    {
        if (string.IsNullOrWhiteSpace(rawInput))
        {
            return null;
        }

        string text = rawInput.Trim();
        if (text.StartsWith('/'))
        {
            text = text[1..];
        }

        int split = text.IndexOfAny([' ', '\t']);
        if (split < 0)
        {
            return null;
        }

        string arg = text[(split + 1)..].Trim();
        if (arg.Length >= 2
            && ((arg[0] == '"' && arg[^1] == '"') || (arg[0] == '\'' && arg[^1] == '\'')))
        {
            arg = arg[1..^1];
        }

        return arg;
    }

    internal static bool TryResolveDirectory(string baseDirectory, string requested, out string fullPath, out string error)
    {
        fullPath = string.Empty;
        error = string.Empty;

        string expanded = ExpandHome(requested);
        try
        {
            string candidate = Path.IsPathRooted(expanded)
                ? expanded
                : Path.Combine(baseDirectory, expanded);
            fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            error = $"invalid directory '{requested}': {ex.Message}";
            return false;
        }

        if (!Directory.Exists(fullPath))
        {
            error = $"directory not found: {fullPath}";
            return false;
        }

        return true;
    }

    private static string ExpandHome(string path)
    {
        if (path.Length == 0 || path[0] != '~')
        {
            return path;
        }

        if (path.Length > 1 && path[1] is not ('/' or '\\'))
        {
            return path;
        }

        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrEmpty(home))
        {
            return path;
        }

        return path.Length == 1 ? home : Path.Combine(home, path[2..]);
    }
}
