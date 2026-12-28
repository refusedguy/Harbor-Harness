using System.Collections.Immutable;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Sessions;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.Auth;
using Harbor.Ui.Framework.Diagnostics;
using Harbor.Ui.App.Panels;
using Harbor.Ui.App.SessionPicker;
using Microsoft.Extensions.Logging;

using Harbor.Ui.App.State;
using Harbor.Ui.Framework.State;
using Harbor.Ui.App.Settings;
using Harbor.Ui.App.Overlays;
namespace Harbor.Tui.CellForge.UiDebug;

/// <summary>In-memory preferences store used by headless UI debug sessions.</summary>
internal sealed class UiDebugSettingsStore(UiSettings initial) : IClientPreferencesStore
{
    public UiSettings Current { get; private set; } = initial;

    public Result<UiSettings> Load() => Result.Success(Current);

    public Result Save(UiSettings settings)
    {
        Current = settings ?? throw new ArgumentNullException(nameof(settings));
        return Result.Success();
    }
}

/// <summary>Deterministic diagnostic log sink for the Logs panel in UI debug sessions.</summary>
internal sealed class UiDebugDiagnosticsPanel : IDiagnosticsPanel
{
    private readonly List<DiagnosticEntry> _entries =
    [
        new(new DateTimeOffset(2026, 12, 26, 10, 0, 0, TimeSpan.Zero), LogLevel.Information, "Harbor.Hosting", "host started"),
        new(new DateTimeOffset(2026, 12, 26, 10, 0, 1, TimeSpan.Zero), LogLevel.Debug, "Harbor.Tui.CellForge.Rendering", "paint frame 1"),
        new(new DateTimeOffset(2026, 12, 26, 10, 0, 2, TimeSpan.Zero), LogLevel.Warning, "Harbor.Tui.CellForge.LayoutCache", "layout cache miss"),
        new(new DateTimeOffset(2026, 12, 26, 10, 0, 3, TimeSpan.Zero), LogLevel.Information, "Harbor.Application", "tool call edit completed"),
        new(new DateTimeOffset(2026, 12, 26, 10, 0, 4, TimeSpan.Zero), LogLevel.Error, "Harbor.Providers", "provider request failed: timeout"),
        new(new DateTimeOffset(2026, 12, 26, 10, 0, 5, TimeSpan.Zero), LogLevel.Information, "Harbor.Application", "retry succeeded"),
    ];

    private DateTimeOffset _next = new(2026, 12, 26, 10, 0, 6, TimeSpan.Zero);

    public void Log(LogLevel level, string category, string message)
    {
        _entries.Add(new DiagnosticEntry(_next, level, category ?? string.Empty, message ?? string.Empty));
        _next = _next.AddSeconds(1);
    }

    public IReadOnlyList<DiagnosticEntry> GetRecent(int max = 100)
    {
        if (max <= 0 || _entries.Count == 0)
        {
            return Array.Empty<DiagnosticEntry>();
        }

        int start = Math.Max(0, _entries.Count - max);
        return _entries.GetRange(start, _entries.Count - start);
    }

    public void Clear() => _entries.Clear();
}

/// <summary>Deterministic in-memory panel-data gateway for the File Tree panel.</summary>
internal sealed class UiDebugFileTreeLoader : IPanelDataGateway
{
    public int InFlightCount => 0;

    public Task<CSharpFunctionalExtensions.Result<Harbor.Ipc.PanelDataResult>> QueryPanelDataAsync(
        Harbor.Ipc.PanelDataQuery query,
        CancellationToken ct = default) =>
        Harbor.Ipc.HarborClientErrors.UnsupportedAsync<Harbor.Ipc.PanelDataResult>(nameof(QueryPanelDataAsync));

    public void RequestFileTree(string panelId, string directory, HarborUiStore? store)
    {
        if (string.IsNullOrEmpty(panelId) || string.IsNullOrEmpty(directory) || store is null)
        {
            return;
        }

        FileTreeSnapshot current = store.State.Workspace.FileTreeFor(panelId, directory);
        if (current.Status is AsyncStatus.Success or AsyncStatus.Error)
        {
            return;
        }

        _ = store.Dispatch(new HarborAppMsg.SetFileTreeLoaded(panelId, directory, BuildEntries(directory)));
    }

    public void CancelPanelLoad(string panelId)
    {
    }

    private static ImmutableArray<FileTreeEntry> BuildEntries(string directory)
    {
        string root = directory.TrimEnd('/', '\\');
        string Join(string name) => root.Length == 0 ? "/" + name : root + "/" + name;

        ImmutableArray<FileTreeEntry> srcChildren =
        [
            new FileTreeEntry("Harbor.App.Cli.csproj", Join("src/Harbor.App.Cli.csproj"), IsDirectory: false, IsHidden: false),
            new FileTreeEntry("Program.cs", Join("src/Program.cs"), IsDirectory: false, IsHidden: false),
            new FileTreeEntry("Program.Console.cs", Join("src/Program.Console.cs"), IsDirectory: false, IsHidden: false),
        ];
        ImmutableArray<FileTreeEntry> docsChildren =
        [
            new FileTreeEntry("UI_AND_DESIGN.md", Join("docs/UI_AND_DESIGN.md"), IsDirectory: false, IsHidden: false),
            new FileTreeEntry("UI_ARTIFACTS.md", Join("docs/UI_ARTIFACTS.md"), IsDirectory: false, IsHidden: false),
        ];
        return
        [
            new FileTreeEntry("src", Join("src"), IsDirectory: true, IsHidden: false, Children: srcChildren),
            new FileTreeEntry("docs", Join("docs"), IsDirectory: true, IsHidden: false, Children: docsChildren),
            new FileTreeEntry("README.md", Join("README.md"), IsDirectory: false, IsHidden: false),
            new FileTreeEntry("Harbor.slnx", Join("Harbor.slnx"), IsDirectory: false, IsHidden: false),
            new FileTreeEntry(".gitignore", Join(".gitignore"), IsDirectory: false, IsHidden: true),
        ];
    }
}

/// <summary>Minimal deterministic session store backing the Subagents and session panels.</summary>
internal sealed class UiDebugSessionStore : ISessionStore
{
    private static readonly DateTimeOffset FixedTime = new(9999, 12, 31, 23, 59, 59, TimeSpan.Zero);

    private readonly Dictionary<string, Session> _sessions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IReadOnlyList<AgentMessage>> _messages = new(StringComparer.Ordinal);

    public UiDebugSessionStore(string activeSessionId)
    {
        Session parent = Build(activeSessionId, "Harbor workspace", "code", null, SessionKind.User, SessionStatus.Idle);
        _sessions[parent.Id] = parent;
        AddChild(activeSessionId, "sub-explore", "Explore parsers", "explore", SessionStatus.Working,
            "found parser entry points\nchecked scenario runner\nready to report");
        AddChild(activeSessionId, "sub-plan", "Plan panel dock", "plan", SessionStatus.Done,
            "mapped dock contracts\nconfirmed single-active rule");
        AddChild(activeSessionId, "sub-review", "Review overlay order", "code", SessionStatus.Error,
            "overlay stack check failed\nz-order conflict: palette above modal");
    }

    private void AddChild(
        string parentId,
        string id,
        string title,
        string agent,
        SessionStatus status,
        string transcript)
    {
        Session child = Build(id, title, agent, parentId, SessionKind.Subagent, status);
        _sessions[id] = child;
        var now = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        _messages[id] =
        [
            new UserMessage("u-" + id, id, now, "Inspect this part of the UI state.", agent, "test/model"),
            new AssistantMessage(
                "a-" + id,
                id,
                now.AddSeconds(1),
                [new TextPart(transcript)],
                StopReason.Stop,
                new Usage(0, 0),
                "test/model"),
        ];
    }

    private static Session Build(
        string id,
        string title,
        string agent,
        string? parentId,
        SessionKind kind,
        SessionStatus status)
    {
        Session session = Session.Create("/work/harbor", agent, "kilocode", "test/model", title);
        return session with
        {
            Id = id,
            ParentSessionId = parentId,
            Kind = kind,
            Status = status,
            CreatedAt = FixedTime,
            UpdatedAt = FixedTime,
        };
    }

    public Task<Result<Session>> CreateAsync(
        string directory,
        string agentName,
        string providerId,
        string modelId,
        CancellationToken ct = default) =>
        Task.FromResult(Result.Failure<Session>("headless ui debug store is read-only"));

    public Task<Result<Session>> GetAsync(string sessionId, CancellationToken ct = default) =>
        _sessions.TryGetValue(sessionId, out Session? session)
            ? Task.FromResult(Result.Success(session))
            : Task.FromResult(Result.Failure<Session>($"Session '{sessionId}' not found."));

    public Task<Result<IReadOnlyList<Session>>> ListAsync(string? projectId = null, CancellationToken ct = default) =>
        Task.FromResult(Result.Success<IReadOnlyList<Session>>([.. _sessions.Values]));

    public Task<Result> AppendMessageAsync(string sessionId, AgentMessage message, CancellationToken ct = default) => Ok();

    public Task<Result> UpdateMessageAsync(string sessionId, AgentMessage message, CancellationToken ct = default) => Ok();

    public Task<Result<IReadOnlyList<AgentMessage>>> GetMessagesAsync(string sessionId, CancellationToken ct = default) =>
        _messages.TryGetValue(sessionId, out IReadOnlyList<AgentMessage>? messages)
            ? Ok(messages)
            : Task.FromResult(Result.Failure<IReadOnlyList<AgentMessage>>($"Session '{sessionId}' not found."));

    public Task<Result> DeleteAsync(string sessionId, CancellationToken ct = default) => Ok();

    public Task<Result> UpdateAsync(Session session, CancellationToken ct = default) => Ok();

    public Task<Result<SessionMetadata>> GetStatsAsync(string sessionId, CancellationToken ct = default) => Ok(SessionMetadata.Empty);

    public Task<Result> UpdateStatsAsync(string sessionId, SessionMetadata metadata, CancellationToken ct = default) => Ok();

    public Task<Result<int>> DeleteMessagesAfterAsync(string sessionId, string messageId, CancellationToken ct = default) => Ok(0);

    private static Task<Result> Ok() => Task.FromResult(Result.Success());

    private static Task<Result<T>> Ok<T>(T value) => Task.FromResult(Result.Success(value));
}

/// <summary>Deterministic fixture data shared by the built-in gallery and overlay scenarios.</summary>
internal static class UiDebugFixtures
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);

    public static ImmutableArray<DiagnosticIssue> DiagnosticsIssues { get; } =
    [
        new(DiagnosticIssueSource.LanguageServer, DiagnosticIssueSeverity.Error, "csharp", "src/Harbor.App.Cli/Program.cs", 42, "CS0029: Cannot implicitly convert type 'string' to 'int'"),
        new(DiagnosticIssueSource.LanguageServer, DiagnosticIssueSeverity.Warning, "csharp", "src/Harbor.App.Cli/Commands/UiDebugVerb.cs", 18, "CS0168: Variable declared but never used"),
        new(DiagnosticIssueSource.ToolOutput, DiagnosticIssueSeverity.Error, "csharp", null, 0, "error CS8803: Top-level statements must precede namespace declarations"),
        new(DiagnosticIssueSource.ToolOutput, DiagnosticIssueSeverity.Information, "warning", null, 0, "warning: obsolete API usage in tests"),
    ];

    public static IReadOnlyList<ModelPickerProviderInfo> ModelProviders { get; } =
    [
        new("openrouter", "OpenRouter", RequiresApiKey: true, HasApiKey: true),
        new("kilocode", "Kilocode", RequiresApiKey: true, HasApiKey: true),
        new("anthropic", "Anthropic", RequiresApiKey: true, HasApiKey: false),
        new("openai", "OpenAI", RequiresApiKey: true, HasApiKey: true),
        new("ollama", "Ollama", RequiresApiKey: false, HasApiKey: true, IsLocal: true),
    ];

    public static IReadOnlyList<ModelPickerModel> Models { get; } =
    [
        new("deepseek/deepseek-v4.1-flash-1214", "openrouter", "DeepSeek V4.1 Flash", 164_000, "$0.10 / $0.30", IsFree: false),
        new("anthropic/claude-sonnet-4.5", "openrouter", "Claude Sonnet 4.5", 200_000, "$3.00 / $15.00", IsFree: false),
        new("demo-free", "kilocode", "Demo free model", 128_000, "$0.00 / $0.00", IsFree: true),
        new("claude-sonnet-4-5", "anthropic", "Claude Sonnet 4.5", 200_000, "$3.00 / $15.00", IsFree: false),
        new("claude-haiku-4-5", "anthropic", "Claude Haiku 4.5", 200_000, "$1.00 / $5.00", IsFree: false),
        new("gpt-5.2", "openai", "GPT-5.2", 400_000, "$2.50 / $10.00", IsFree: false),
        new("llama3.2", "ollama", "Llama 3.2", 128_000, "$0.00 / $0.00", IsFree: true, IsLocalProvider: true),
    ];

    public static IReadOnlyList<SessionPickerEntry> SessionPickerEntries { get; } =
    [
        new(
            "s1",
            "Fix overlay z-order and screenshot gallery",
            "/work/harbor",
            "main · 1/2/3",
            IsActive: true,
            LastActivityAt: FixedNow.AddMinutes(-2),
            MessageCount: 42,
            Model: "kilocode/test/model",
            IsPinned: true,
            Status: SessionPickerStatus.Running,
            Agent: "code",
            IsDirty: true,
            Branch: "w16/ui-debug-gallery",
            RecentPrompt: "render every UI state to contact sheets",
            Tokens: 18400),
        new(
            "s2",
            "Settings categories naming pass",
            "/work/harbor",
            "feature/settings",
            LastActivityAt: FixedNow.AddMinutes(-18),
            MessageCount: 17,
            Model: "openrouter/deepseek",
            Status: SessionPickerStatus.Permission,
            Agent: "code",
            Branch: "feature/settings",
            RecentPrompt: "rename General and Appearance groups",
            Tokens: 7200),
        new(
            "s3",
            "Mascot welcome overlap check",
            "/work/harbor",
            "w16/shell-fixes",
            LastActivityAt: FixedNow.AddHours(-3),
            MessageCount: 9,
            Model: "anthropic/claude",
            Status: SessionPickerStatus.Unread,
            Agent: "plan",
            Branch: "w16/shell-fixes",
            RecentPrompt: "compare welcome bubble and mascot rectangles",
            Tokens: 3400),
        new(
            "s4",
            "Docs lane link cleanup",
            "/work/harbor-other",
            "dev",
            LastActivityAt: FixedNow.AddDays(-1),
            MessageCount: 5,
            Model: "kilocode/demo-model",
            Agent: "code",
            RecentPrompt: "refresh docs links",
            Tokens: 900),
    ];

    public static IReadOnlyList<ProviderAuthProvider> ProviderAuthProviders { get; } =
    [
        new("openrouter", "OpenRouter", "Access models from many providers with one key.", RequiresApiKey: true, HasKey: true,
            KeyPageUrl: "https://openrouter.ai/keys", Fingerprint: new ProviderKeyFingerprint(32, "9f2a"), LiveCheck: "checked 2m ago"),
        new("anthropic", "Anthropic", "Claude models with prompt caching and extended thinking.", RequiresApiKey: true, HasKey: false,
            KeyPageUrl: "https://console.anthropic.com/settings/keys"),
        new("openai", "OpenAI", "GPT models through the Responses API.", RequiresApiKey: true, HasKey: false,
            KeyPageUrl: "https://platform.openai.com/api-keys"),
        new("kilocode", "Kilocode", "Free models available without a credit card.", RequiresApiKey: true, HasKey: true,
            KeyPageUrl: "https://kilocode.ai/keys", Fingerprint: new ProviderKeyFingerprint(24, "7c1d")),
        new("ollama", "Ollama", "Run models locally without an API key.", RequiresApiKey: false, HasKey: true,
            SetupHint: "Endpoint host:port, default http://127.0.0.1:11434 (set OLLAMA_HOST or baseUrl)"),
        new("cerebras", "Cerebras", "Fast hosted inference.", RequiresApiKey: true, HasKey: false, IsAvailable: false),
    ];

    public static IReadOnlyList<FilePickerItem> FilePickerItems { get; } =
    [
        new("src/Harbor.App.Cli/Program.cs", "C# · entry point", false,
            ["using Harbor.App.Cli;", "using Harbor.App.Cli.Hosting;", "", "return await Program.Main(args);"]),
        new("src/Harbor.App.Cli/Commands/UiDebugVerb.cs", "C# · CLI verb", false,
            ["internal static class CafUiDebugCommands", "{", "    // headless UI debug entry point", "}"]),
        new("src/Harbor.Tui.CellForge/UiDebug/UiDebugSession.cs", "C# · snapshot driver", false,
            ["public sealed partial class UiDebugSession", "// drives ChatScreen + LayoutTree"]),
        new("docs/UI_ARTIFACTS.md", "Markdown · real-terminal artifacts", false,
            ["# Interactive UI artifacts", "Real-terminal captures via Ghostty and tmux."]),
        new("docs/UI_AND_DESIGN.md", "Markdown · design system", false,
            ["# UI and design", "One design system behind every surface."]),
    ];

    public static ImmutableArray<SessionInfo> SessionInfos(string activeSessionId)
    {
        string active = string.IsNullOrWhiteSpace(activeSessionId) ? "s1" : activeSessionId;
        return
        [
            new(SessionId.Create(active), "Fix overlay z-order", FixedNow.AddMinutes(-30), FixedNow.AddMinutes(-2), "active"),
            new(SessionId.Create("s2"), "Settings categories naming pass", FixedNow.AddHours(-1), FixedNow.AddMinutes(-18), "idle"),
            new(SessionId.Create("s3"), "Mascot welcome overlap check", FixedNow.AddHours(-4), FixedNow.AddHours(-3), "unread"),
            new(SessionId.Create("s4"), "Docs lane link cleanup", FixedNow.AddDays(-2), FixedNow.AddDays(-1), "idle"),
        ];
    }
}
