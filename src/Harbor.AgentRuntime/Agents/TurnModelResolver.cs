namespace Harbor.Application.Agents;

/// <summary>
///     Resolves the provider id, LLM client and concrete model for a run.
///     Owns the parse → client → catalog chain and the single failure exit that
///     the turn orchestration reads as a value.
/// </summary>
/// <remarks>
///     The scoped-provider seam (#1736) lives here: with a scoped resolver the
///     client and catalog both come from the scope the agent runs in; without
///     one both come from the process-wide registry, which is what every run
///     used before scopes existed.
/// </remarks>
internal sealed class TurnModelResolver(
    IProviderRegistry providers,
    IScopedProviderResolver? scopedProviders = null)
{
    /// <summary>
    ///     Resolve the provider id, LLM client and concrete model for a run.
    ///     Errors are routed structurally by a flat Bind chain (parse → client →
    ///     catalog): any step failing short-circuits to the single Match exit.
    ///     The "model may be absent" case is expressed as <see cref="Maybe{T}" />
    ///     → ToResult rather than a null-check convention.
    /// </summary>
    internal async Task<Result<(ILlmClient Client, ModelInfo Model)>> ResolveModelAsync(
        AgentDefinition agent,
        CancellationToken ct)
    {
        // ROP boundary #101: flat Bind railway with one Match exit — no nested
        // ifs, no IsFailure + .Value double-inspection.
        Result<(ILlmClient Client, IReadOnlyList<ModelInfo> Catalog)> provider =
            await ProviderId.TryCreate(agent.ProviderId)
                .Bind(id => ResolveClient(agent, id).Map(client => (id, client)))
                .Bind(async t => (await ResolveCatalog(agent, t.id, ct).ConfigureAwait(false))
                    .Map(models => (t.client, models)))
                .ConfigureAwait(false);

        return provider.Match(
            catalog => FindModel(catalog.Catalog, agent.Model)
                .ToResult($"Model '{agent.Model}' not found in provider '{agent.ProviderId}'.")
                .Map(m => (Client: catalog.Client, Model: m)),
            error => Result.Failure<(ILlmClient Client, ModelInfo Model)>(error));
    }

    /// <summary>
    ///     Resolve the LLM client a run sees (#1736).
    /// </summary>
    private Result<ILlmClient> ResolveClient(AgentDefinition agent, ProviderId providerId)
    {
        if (scopedProviders is null)
        {
            return providers.GetClient(providerId);
        }

        ServiceScope scope = scopedProviders.ScopeFor(agent.Name);
        return scopedProviders.GetClient(scope, providerId);
    }

    /// <summary>
    ///     Resolve the model catalog a run reads (#1736).
    /// </summary>
    /// <remarks>
    ///     The catalog comes from the same place the client does — the scoped
    ///     client's own list when the scope declares one, the process-wide
    ///     cached catalog otherwise. A run that read one provider's catalog and
    ///     called another provider's client would fail on a model that is
    ///     perfectly available.
    /// </remarks>
    private Task<Result<IReadOnlyList<ModelInfo>>> ResolveCatalog(
        AgentDefinition agent,
        ProviderId providerId,
        CancellationToken ct)
    {
        if (scopedProviders is null)
        {
            return providers.GetModelsCachedAsync(providerId, ct);
        }

        ServiceScope scope = scopedProviders.ScopeFor(agent.Name);
        return scopedProviders.GetModelsAsync(scope, providerId, ct);
    }

    /// <summary>
    ///     Linear scan for the requested model — avoids LINQ FirstOrDefault delegate allocation.
    ///     Absence is a value (<see cref="Maybe{T}.None" />), never a null pointer.
    /// </summary>
    private static Maybe<ModelInfo> FindModel(IReadOnlyList<ModelInfo> models, string modelId)
    {
        for (int i = 0; i < models.Count; i++)
        {
            if (models[i].Id == modelId)
            {
                return Maybe.From(models[i]);
            }
        }
        return Maybe<ModelInfo>.None;
    }
}
