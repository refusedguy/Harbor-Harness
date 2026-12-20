using Harbor.Abstractions.Permissions;
using Harbor.Abstractions.Sessions;
using Harbor.Application.Configuration;
using Harbor.Application.Permissions;
using Harbor.Application.Resilience;
using Harbor.Application.Sessions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Harbor.Hosting;

internal static class IntelligenceModule
{
    /// <summary>Compaction + permission services over the published registries.</summary>
    internal static IServiceCollection AddHarborIntelligence(
        this IServiceCollection services,
        HarborCompositionContext ctx)
    {
        services.AddSingleton<ICompactionService>(sp => new CompactionService(
            sp.GetRequiredService<ITokenTracker>(),
            sp.GetRequiredService<Harbor.Abstractions.Providers.IProviderRegistry>(),
            sp.GetRequiredService<ILogger<CompactionService>>(),
            ctx.Harbor.SecondaryModel,
            sp.GetRequiredService<IRetryPolicy>(),
            ctx.Common.CompactionKeepRecentTokens,
            ctx.Common.CompactionTailTurns));
        // #1612: history-shaping seam for the turn pipeline — a stateless
        // forwarder, shared process-wide like the extraction policies below.
        services.AddSingleton<ICompactionView>(CompactionView.Instance);
        // #178: path-extraction policies (Strategy) — a new file-based tool
        // registers an IPathExtractionPolicy instead of editing the permission
        // core. Order matters: first Handles win, legacy fallback is terminal.
        services.AddSingleton<IPathExtractionPolicy>(PathArgExtractionPolicy.Instance);
        services.AddSingleton<IPathExtractionPolicy>(LegacyArgExtractionPolicy.Instance);
        // #3411: one process-wide overlay is the entry point for every permission
        // check. Session decisions and the permission mode live here; the default
        // Supervised mode with no recorded decisions leaves ruleset behavior as it
        // was. Session code reaches the same instance through DI.
        services.AddSingleton<SessionPermissionOverlay>();
        services.AddSingleton<IPermissionService>(sp => PermissionServiceFactory.Create(sp));
        // #49 PR1: runtime-owned approval/cancellation coordinator — the single
        // ingress for run cancellation and the linearization point for gate
        // decisions vs cancel. Stateless w.r.t. the agent (takes IAgentRunner
        // per RequestCancel), so no construction-time ordering constraints.
        services.AddSingleton<IApprovalCoordinator>(sp => new ApprovalCoordinator(
            sp.GetRequiredService<ILogger<ApprovalCoordinator>>()));
        return services;
    }
}

/// <summary>
///     The single Hosting-owned factory for <see cref="PermissionService" />.
///     App composition roots that override the asker call this same factory so
///     the live safety-policy delegate, path policies, overlay and config store
///     cannot drift between the default and interactive paths.
/// </summary>
public static class PermissionServiceFactory
{
    /// <summary>Construct a permission service over the composed dependency graph.</summary>
    /// <param name="services">The composition container.</param>
    /// <param name="userAsker">Optional interactive asker override.</param>
    public static PermissionService Create(
        IServiceProvider services,
        Func<PermissionRequest, CancellationToken, Task<PermissionResponse>>? userAsker = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        return new PermissionService(
            services.GetRequiredService<Harbor.Abstractions.Agents.IAgentRegistry>(),
            services.GetRequiredService<ILogger<PermissionService>>(),
            userAsker,
            workspaceRoot: Directory.GetCurrentDirectory(),
            configStore: services.GetService<IPermissionConfigStore>(),
            pathPolicies: services.GetServices<IPathExtractionPolicy>(),
            // #557: the guards are the ones the TOOL REGISTRY derived from what each
            // tool declares on ITool.SafetyProfile — not a static name list. Read
            // through a delegate so a tool registered later (a plugin, a hot reload)
            // is guarded from its very first permission check.
            safetyPolicies: () => services.GetRequiredService<IToolRegistry>().SafetyPolicies,
            overlay: services.GetRequiredService<SessionPermissionOverlay>());
    }
}
