using System.Diagnostics;
using System.Text.RegularExpressions;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Filesystem;
using Harbor.App.Cli.Repl;
using Harbor.Tui.CellForge.Host;
using Microsoft.Extensions.Logging.Abstractions;

namespace Harbor.App.Cli.Commands;

/// <summary>
///     <c>harbor prompt list|show|send|install|uninstall</c> — manage and run
///     named prompts, the Harbor equivalent of Puck's named prompts
///     (<c>ship</c>, <c>update-base</c>, <c>review</c>, …) from issue #2676.
///     A prompt is a single Markdown file <c>&lt;name&gt;.md</c>. Global prompts
///     live in <c>~/.harbor/prompts</c>, project-local ones in
///     <c>&lt;cwd&gt;/.harbor/prompts</c>; project shadows global. The file may
///     start with a <c>---</c> frontmatter block carrying a
///     <c>description:</c> line — everything after the closing delimiter is
///     the prompt body sent to the agent.
/// </summary>
/// <remarks>
///     <c>send</c> substitutes <c>{{args}}</c> with the joined extra words and
///     <c>{{1}}</c>, <c>{{2}}</c>, … with the corresponding positional word,
///     then forwards the resolved text to <see cref="AskVerb" />. No new seam,
///     no reflection, no AOT-hostile constructs: this is a CLI-local command
///     following <see cref="SkillsCommand" />.
/// </remarks>
public sealed partial class PromptsCommand
{
    private readonly TextWriter _output;
    private readonly TextWriter _error;
    private readonly string _globalRoot;
    private readonly string _projectRoot;
    private readonly Func<string, Task<int>> _sender;
    private readonly Func<string?, string?> _getEnv;
    private readonly Func<string, string, int?> _launchEditor;
    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

    public PromptsCommand(
        TextWriter output,
        TextWriter error,
        string? globalRoot = null,
        string? projectRoot = null,
        Func<string, Task<int>>? sender = null,
        Func<string?, string?>? getEnv = null,
        Func<string, string, int?>? launchEditor = null)
    {
        _output = output;
        _error = error;
        _globalRoot = globalRoot ?? Path.Combine(HarborPaths.GetHarborHome(), "prompts");
        _projectRoot = projectRoot ?? Path.Combine(Directory.GetCurrentDirectory(), ".harbor", "prompts");
        _sender = sender ?? (text => AskVerb.RunAsync(NullLogger.Instance, [text]));
        _getEnv = getEnv ?? (name => name is null ? null : Environment.GetEnvironmentVariable(name));
        _launchEditor = launchEditor ?? LaunchEditor;
    }

    public string Name => "prompt";

    public Task<int> ExecuteAsync(string[] args, CancellationToken ct = default)
    {
        string sub = args.Length > 0 ? args[0].ToLowerInvariant() : "list";
        return sub switch
        {
            "list" => ListAsync(),
            "show" => ShowAsync(args.Skip(1).ToArray()),
            "send" => SendAsync(args.Skip(1).ToArray()),
            "install" => InstallAsync(args.Skip(1).ToArray()),
            "uninstall" or "remove" or "rm" => UninstallAsync(args.Skip(1).ToArray()),
            "edit" => EditAsync(args.Skip(1).ToArray()),
            _ => PrintUsage()
        };
    }

    private async Task<int> ListAsync()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var roots = new[] { (_projectRoot, "project"), (_globalRoot, "global") };
        foreach ((string root, string scope) in roots)
        {
            if (!Directory.Exists(root))
                continue;

            var files = Directory.EnumerateFiles(root, "*.md")
                .OrderBy(static f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase);
            foreach (string file in files)
            {
                string name = Path.GetFileNameWithoutExtension(file);
                if (!PlainPromptName().IsMatch(name) || !seen.Add(name))
                    continue;

                var (description, _) = Parse(await File.ReadAllTextAsync(file).ConfigureAwait(false));
                _output.WriteLine(description.Length > 0
                    ? $"{name} [{scope}] - {description}"
                    : $"{name} [{scope}]");
            }
        }

        if (seen.Count == 0)
            _output.WriteLine("(no prompts installed)");
        return 0;
    }

    private async Task<int> ShowAsync(string[] args)
    {
        if (args.Length == 0 || !PlainPromptName().IsMatch(args[0]))
            return await Usage("Usage: harbor prompt show <name>").ConfigureAwait(false);

        var doc = await ResolveAsync(args[0]).ConfigureAwait(false);
        if (doc is null)
            return await NoSuchPrompt(args[0]).ConfigureAwait(false);

        _output.WriteLine(doc.Body);
        return 0;
    }

    private async Task<int> SendAsync(string[] args)
    {
        if (args.Length == 0 || !PlainPromptName().IsMatch(args[0]))
            return await Usage("Usage: harbor prompt send <name> [args...]").ConfigureAwait(false);

        var doc = await ResolveAsync(args[0]).ConfigureAwait(false);
        if (doc is null)
            return await NoSuchPrompt(args[0]).ConfigureAwait(false);

        string[] extra = args.Skip(1).ToArray();
        string prompt = Substitute(doc.Body, extra);
        return await _sender(prompt).ConfigureAwait(false);
    }

    private static string Substitute(string body, string[] args)
    {
        string result = body.Replace("{{args}}", string.Join(' ', args), StringComparison.Ordinal);
        for (int i = 0; i < args.Length; i++)
            result = result.Replace("{{" + (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + "}}", args[i], StringComparison.Ordinal);
        return result;
    }

    private async Task<int> InstallAsync(string[] args)
    {
        bool force = args.Contains("--force", StringComparer.Ordinal);
        bool toProject = args.Contains("--project", StringComparer.Ordinal);
        string? source = args.TryFirst(a => !a.StartsWith('-')).GetValueOrDefault();
        if (source is null)
            return await Usage("Usage: harbor prompt install <prompt.md> [--project] [--force]").ConfigureAwait(false);

        if (!".md".Equals(Path.GetExtension(source), StringComparison.OrdinalIgnoreCase) || !File.Exists(source))
        {
            await _error.WriteLineAsync($"Not an installable prompt (.md file): '{source}'").ConfigureAwait(false);
            return 1;
        }

        string name = Path.GetFileNameWithoutExtension(source);
        if (!PlainPromptName().IsMatch(name))
        {
            await _error.WriteLineAsync($"Invalid prompt name '{name}'.").ConfigureAwait(false);
            return 1;
        }

        string root = Path.GetFullPath(toProject ? _projectRoot : _globalRoot);
        string target = Path.GetFullPath(Path.Combine(root, name + ".md"));
        if (!target.StartsWith(root, PathComparison))
        {
            await _error.WriteLineAsync("Resolved target escaped the prompts root — refusing.").ConfigureAwait(false);
            return 1;
        }

        if (File.Exists(target) && !force)
        {
            await _error.WriteLineAsync($"{target} already exists; pass --force to overwrite.").ConfigureAwait(false);
            return 1;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        await File.WriteAllTextAsync(target, await File.ReadAllTextAsync(source).ConfigureAwait(false)).ConfigureAwait(false);
        await _output.WriteLineAsync($"Installed {(toProject ? "project" : "global")} prompt → {target}").ConfigureAwait(false);
        return 0;
    }

    private async Task<int> UninstallAsync(string[] args)
    {
        string? name = args.TryFirst(a => !a.StartsWith('-')).GetValueOrDefault();
        if (name is null || !PlainPromptName().IsMatch(name))
            return await Usage("Usage: harbor prompt uninstall <name>").ConfigureAwait(false);

        foreach (string root in new[] { _projectRoot, _globalRoot })
        {
            string rootFull = Path.GetFullPath(root);
            string candidate = Path.GetFullPath(Path.Combine(rootFull, name + ".md"));
            if (!candidate.StartsWith(rootFull, PathComparison) || !File.Exists(candidate))
                continue;

            File.Delete(candidate);
            await _output.WriteLineAsync($"Uninstalled {candidate}").ConfigureAwait(false);
            return 0;
        }

        await _error.WriteLineAsync($"No prompt named '{name}' found in {_projectRoot} or {_globalRoot}.").ConfigureAwait(false);
        return 1;
    }

    /// <summary>
    ///     <c>harbor prompt edit [text...]</c> (#3251): open the prompt draft in
    ///     <c>$VISUAL</c>/<c>$EDITOR</c> via a temp file and print the edited text.
    /// </summary>
    private async Task<int> EditAsync(string[] args)
    {
        string initial = string.Join(' ', args);
        string temp = Path.Combine(Path.GetTempPath(), $"harbor-prompt-{Guid.NewGuid():N}.md");
        try
        {
            await File.WriteAllTextAsync(temp, initial).ConfigureAwait(false);
            string editor = ExternalEditorScope.ResolveEditor(_getEnv);
            int? exitCode = _launchEditor(editor, temp);
            if (exitCode is null)
            {
                await _error.WriteLineAsync("prompt edit: could not start editor.").ConfigureAwait(false);
                return 1;
            }
            if (exitCode != 0)
            {
                await _error.WriteLineAsync(
                    $"prompt edit: editor exited with code {exitCode.Value}.").ConfigureAwait(false);
                return 1;
            }

            string edited = await File.ReadAllTextAsync(temp).ConfigureAwait(false);
            await _output.WriteAsync(edited).ConfigureAwait(false);
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await _error.WriteLineAsync($"prompt edit: {ex.Message}").ConfigureAwait(false);
            return 1;
        }
        finally
        {
            try
            {
                if (File.Exists(temp))
                    File.Delete(temp);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _ = ex;
            }
        }
    }

    private static int? LaunchEditor(string editor, string filePath)
    {
        (string fileName, string arguments) = ExternalEditorScope.SplitCommand(editor);
        string quotedPath = filePath.Any(char.IsWhiteSpace)
            ? "\"" + filePath.Replace("\"", "\\\"", StringComparison.Ordinal) + "\""
            : filePath;
        string combined = string.IsNullOrEmpty(arguments) ? quotedPath : arguments + " " + quotedPath;
        var startInfo = new ProcessStartInfo(fileName)
        {
            Arguments = combined,
            UseShellExecute = false,
            RedirectStandardInput = false,
            RedirectStandardOutput = false,
            RedirectStandardError = false,
        };
        try
        {
            using Process? child = Process.Start(startInfo);
            if (child is null)
                return null;
            child.WaitForExit();
            return child.ExitCode;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _ = ex;
            return null;
        }
    }

    private async Task<PromptDoc?> ResolveAsync(string name)
    {
        foreach (string root in new[] { _projectRoot, _globalRoot })
        {
            string path = Path.GetFullPath(Path.Combine(root, name + ".md"));
            if (!File.Exists(path))
                continue;

            var (_, body) = Parse(await File.ReadAllTextAsync(path).ConfigureAwait(false));
            return new PromptDoc(body);
        }
        return null;
    }

    private Task<int> NoSuchPrompt(string name)
    {
        _error.WriteLine($"No prompt named '{name}' found in {_projectRoot} or {_globalRoot}.");
        return Task.FromResult(1);
    }

    private Task<int> Usage(string text)
    {
        _error.WriteLine(text);
        return Task.FromResult(2);
    }

    private Task<int> PrintUsage()
    {
        _error.WriteLine("""
                         Usage: harbor prompt [list|show|send|install|uninstall|edit]
                           prompt list                       show global + project prompts (project shadows global)
                           prompt show <name>                print the resolved prompt body
                           prompt send <name> [args...]      run a named prompt through the agent
                           prompt install <prompt.md>        copy into ~/.harbor/prompts (--project targets <cwd>/.harbor/prompts)
                           prompt uninstall <name>           remove from either scope
                           prompt edit [text...]             edit a prompt draft in $EDITOR and print the result
                         """);
        return Task.FromResult(2);
    }

    /// <summary>Split an optional <c>---</c> frontmatter block from the prompt body.</summary>
    private static (string Description, string Body) Parse(string text)
    {
        if (!text.StartsWith("---\n", StringComparison.Ordinal) &&
            !text.StartsWith("---\r\n", StringComparison.Ordinal))
            return (string.Empty, text.Trim());

        using var reader = new StringReader(text);
        _ = reader.ReadLine(); // opening delimiter
        string description = string.Empty;
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (line.Trim() == "---")
                break;
            if (line.StartsWith("description:", StringComparison.OrdinalIgnoreCase))
                description = line["description:".Length..].Trim();
        }
        return (description, reader.ReadToEnd().Trim());
    }

    private sealed record PromptDoc(string Body);

    [GeneratedRegex(@"^[A-Za-z0-9._-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex PlainPromptName();
}
