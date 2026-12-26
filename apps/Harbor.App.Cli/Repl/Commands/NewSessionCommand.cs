using System.Collections.Immutable;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Extensions;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Sessions;
using Harbor.App.Cli.Repl;
using Harbor.Application.Configuration;
using Harbor.Registries.Agents;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Projection;
using Harbor.Ui.Framework.Services;
using Harbor.Ui.Framework.State;

namespace Harbor.App.Cli.Repl.Commands;

/// <summary>Fresh session: create, rebind agent, reset timeline/selection/composer.</summary>
internal sealed class NewSessionCommand : IReplCommand
{
    public string Id => "new";
    public IReadOnlyList<string> Aliases => ["new-session"];
    public string Title => "New Session";
    public string Description => "start a fresh chat session";
    public string Group => "Sessions";
    public string? Shortcut => "Ctrl+X n";

    public Task ExecuteAsync(ReplCommandContext ctx, CancellationToken ct) =>
        ExecuteAsync(ctx, ct, "✓ Started fresh session");

    internal async Task ExecuteAsync(ReplCommandContext ctx, CancellationToken ct, string confirmation)
    {
        Ensure.NotNull(ctx);
        var host = ctx.Host;
        if (host.Agent.IsRunning())
        {
            host.Bridge.AppendSystemLine("⚠ Cannot create session while running");
            host.WakeUp();
            return;
        }

        var store = host.SessionStore;
        if (store is null)
        {
            host.Bridge.AppendSystemLine("⇄ сессия недоступна: хост без хранилища сессий");
            host.WakeUp();
            return;
        }

        var configResult = await host.ConfigStore
            .LoadAsync(ct).ConfigureAwait(false);
        // #599: derived from IdentityConfig, never spelled here — a config that
        // failed to load must not become a second home for the default model id.
        string provider = configResult.IsSuccess
            ? configResult.Value.Provider
            : IdentityConfig.FallbackProvider;
        // A session records the BARE model id (the provider travels beside it), so
        // this is the model half of the same single source. Config stores the
        // canonical provider/model reference, so strip a same-provider prefix
        // before handing the pair to the session store.
        string configuredModel = configResult.IsSuccess
            ? configResult.Value.Model
            : IdentityConfig.FallbackModelRef.ToString();
        string model = configuredModel;
        Result<ModelRef> qualified = ModelRef.Qualify(provider, configuredModel);
        if (qualified is { IsSuccess: true, Value: var reference })
        {
            provider = reference.ProviderId.Value;
            model = reference.ModelId;
        }

        string canonicalModel = $"{provider}/{model}";

        var newSession = await store.CreateAsync(Environment.CurrentDirectory, host.SessionModel.Agent, provider, model, ct).ConfigureAwait(false);
        if (newSession.IsFailure)
        {
            host.Bridge.AppendSystemLine($"! {newSession.Error}");
            host.WakeUp();
            return;
        }

        var agentDef = host.AgentRegistry
            .GetAgent(AgentName.Create(host.SessionModel.Agent));
        if (agentDef.IsFailure)
        {
            host.Bridge.AppendSystemLine($"! {agentDef.Error}");
            host.WakeUp();
            return;
        }

        string previousSessionId = host.SessionModel.Id;
        if (host is CellForgeReplRunner runner)
        {
            runner.Sessions.RememberScroll(previousSessionId, host.Store.State.Ui.ScrollOffset);
        }

        host.Agent.Initialize(newSession.Value, agentDef.Value);
        host.SessionModel = newSession.Value;
        host.Bridge.ResetMessageTracking();
        host.Timeline.Clear();
        host.Selection.Clear();
        host.Composer.Buffer.Clear();
        host.Composer.ClearQueued();
        host.Bridge.SetQueuedCount(0);
        host.Attachments?.Clear();
        _ = host.Store.Dispatch(new ChatAppMsg.MarkTabRead(SessionId.Create(previousSessionId)));
        _ = host.Store.Dispatch(new ChatAppMsg.HydrateSession(
            newSession.Value.Model,
            newSession.Value.ProviderId,
            newSession.Value.Agent,
            ImmutableArray<ChatLine>.Empty,
            newSession.Value.Status));
        host.ScrollTimelineToEnd();
        #pragma warning disable CFE0001
        // CFE0001 baseline: the CFE0001 census in CfeValueBaselineTests.
        // Guard upstream is an early return.
        string newDirectory = newSession.Value.Directory;
        #pragma warning restore CFE0001
        if (host.Screen.Sidebar is { } sb)
        {
            sb.State = sb.State with
            {
                #pragma warning disable CFE0001
                // CFE0001 baseline: the CFE0001 census in CfeValueBaselineTests.
                // Guard upstream is an early return.
                SessionId = newSession.Value.Id,
                #pragma warning restore CFE0001
                #pragma warning disable CFE0001
                // CFE0001 baseline: the CFE0001 census in CfeValueBaselineTests.
                // Guard upstream is an early return.
                SessionTitle = newSession.Value.Title,
                #pragma warning restore CFE0001
                Model = canonicalModel,
                #pragma warning disable CFE0001
                // CFE0001 baseline: the CFE0001 census in CfeValueBaselineTests.
                // Guard upstream is an early return.
                Agent = newSession.Value.Agent,
                #pragma warning restore CFE0001
                MessageCount = 0,
                ContextWindow = await host.ResolveContextWindowAsync(provider, model, ct).ConfigureAwait(false),
                Directory = newDirectory,
                DirectoryDisplay = SideBarDirectory.TailTruncate(newDirectory),
                ContextTokens = 0,
                // Fresh session starts counting from zero — otherwise the
                // previous session's totals linger in the sidebar.
                TokensIn = 0,
                TokensOut = 0,
                CostUsd = 0,
                TokensCacheRead = 0,
                TokensCacheWrite = 0,
            };
        }

        await host.SyncSessionsToStoreAsync(ct).ConfigureAwait(false);
        _ = host.Store.Dispatch(new ChatAppMsg.OpenTab(
            new SessionTab(
                SessionId.Create(newSession.Value.Id),
                SessionTabLabel.Format(newSession.Value.Id, newSession.Value.Directory),
                WorkingDirectory: newSession.Value.Directory)));
        string shortId = newSession.Value.Id[..Math.Min(8, newSession.Value.Id.Length)];
        if (host is CellForgeReplRunner newRunner)
        {
            // Re-show the welcome stage for the fresh empty session: the
            // confirmation is a toast, never a timeline line that would make
            // WelcomeEmpty false before the first prompt.
            newRunner.EnableWelcomeSplash($"model: {canonicalModel}");
            newRunner.ApplySessionTitle();
        }

        host.Screen.Toasts.Show($"{confirmation}: {shortId}", ToastKind.Success);
        host.WakeUp();
    }
}
