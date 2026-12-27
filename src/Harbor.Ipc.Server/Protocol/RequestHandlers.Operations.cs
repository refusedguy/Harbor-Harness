namespace Harbor.Ipc.Protocol;

// ── Run ──────────────────────────────────────────────────────────────────────

/// <summary>Handles <see cref="BindSessionRequest" />: take the lease, bind the session, return the descriptor.</summary>
internal sealed class BindSessionRequestHandler(
    HarborDaemonOperations operations,
    SessionLeaseRegistry leases) : IRequestHandler<BindSessionRequest>
{
    public async Task<HarborResponse> HandleAsync(
        BindSessionRequest request,
        RequestContext context,
        CancellationToken ct)
    {
        string? previousOwner = leases.GetOwner(request.SessionId);
        if (!string.IsNullOrEmpty(context.ClientId) && !leases.TryAcquire(request.SessionId, context.ClientId!))
        {
            return new ErrorResponse
            {
                RequestId = request.RequestId,
                Message = $"{HarborClientErrors.SessionBusy}:{request.SessionId}:owner={previousOwner}",
            };
        }

        Result<SessionBinding> result = await operations
            .BindSessionAsync(request.SessionId, request.AgentName, ct)
            .ConfigureAwait(false);
        return result.Match<HarborResponse>(
            binding => new OkResponse
            {
                RequestId = request.RequestId,
                Payload = WireCodec.SerializeDomain(binding, ct),
            },
            error =>
            {
                if (!string.IsNullOrEmpty(context.ClientId) && previousOwner is null)
                {
                    leases.Release(request.SessionId, context.ClientId!);
                }

                return new ErrorResponse { RequestId = request.RequestId, Message = error };
            });
    }
}

/// <summary>Handles <see cref="SteerAgentRequest" /> through the shared daemon operation.</summary>
internal sealed class SteerAgentRequestHandler(HarborDaemonOperations operations)
    : IRequestHandler<SteerAgentRequest>
{
    public async Task<HarborResponse> HandleAsync(
        SteerAgentRequest request,
        RequestContext context,
        CancellationToken ct)
    {
        Result result = await operations.SteerAsync(request.SessionId, request.Message, ct).ConfigureAwait(false);
        return result.Match<HarborResponse>(
            () => new OkResponse { RequestId = request.RequestId },
            error => new ErrorResponse { RequestId = request.RequestId, Message = error });
    }
}

// ── Sessions ─────────────────────────────────────────────────────────────────

/// <summary>Handles <see cref="ListSessionsPageRequest" />.</summary>
internal sealed class ListSessionsPageRequestHandler(HarborDaemonOperations operations)
    : IRequestHandler<ListSessionsPageRequest>
{
    public async Task<HarborResponse> HandleAsync(
        ListSessionsPageRequest request,
        RequestContext context,
        CancellationToken ct)
    {
        var query = new SessionListQuery(request.Limit, request.Cursor, request.ProjectId);
        Result<SessionPage> result = await operations.ListSessionsPageAsync(query, ct).ConfigureAwait(false);
        return result.Match<HarborResponse>(
            page => new OkResponse
            {
                RequestId = request.RequestId,
                Payload = SessionPageCodec.Serialize(page, ct),
            },
            error => new ErrorResponse { RequestId = request.RequestId, Message = error });
    }
}

/// <summary>Handles <see cref="GetSessionStatsRequest" />.</summary>
internal sealed class GetSessionStatsRequestHandler(HarborDaemonOperations operations)
    : IRequestHandler<GetSessionStatsRequest>
{
    public async Task<HarborResponse> HandleAsync(
        GetSessionStatsRequest request,
        RequestContext context,
        CancellationToken ct)
    {
        Result<SessionStatsInfo> result = await operations
            .GetSessionStatsAsync(request.SessionId, ct)
            .ConfigureAwait(false);
        return result.Match<HarborResponse>(
            stats => new OkResponse
            {
                RequestId = request.RequestId,
                Payload = SessionStatsCodec.Serialize(stats, ct),
            },
            error => new ErrorResponse { RequestId = request.RequestId, Message = error });
    }
}

/// <summary>Handles <see cref="GetSessionTreeRequest" />.</summary>
internal sealed class GetSessionTreeRequestHandler(HarborDaemonOperations operations)
    : IRequestHandler<GetSessionTreeRequest>
{
    public async Task<HarborResponse> HandleAsync(
        GetSessionTreeRequest request,
        RequestContext context,
        CancellationToken ct)
    {
        Result<SessionTreeResult> result = await operations
            .GetSessionTreeAsync(request.SessionId, ct)
            .ConfigureAwait(false);
        return result.Match<HarborResponse>(
            tree => new OkResponse
            {
                RequestId = request.RequestId,
                Payload = SessionTreeCodec.Serialize(tree, ct),
            },
            error => new ErrorResponse { RequestId = request.RequestId, Message = error });
    }
}

/// <summary>Handles <see cref="ForkSessionRequest" />.</summary>
internal sealed class ForkSessionRequestHandler(HarborDaemonOperations operations)
    : IRequestHandler<ForkSessionRequest>
{
    public async Task<HarborResponse> HandleAsync(
        ForkSessionRequest request,
        RequestContext context,
        CancellationToken ct)
    {
        Result<Session> result = await operations
            .ForkSessionAsync(request.SessionId, request.MessageId, ct)
            .ConfigureAwait(false);
        return result.Match<HarborResponse>(
            session => new OkResponse
            {
                RequestId = request.RequestId,
                Payload = WireCodec.SerializeDomain(session, ct),
            },
            error => new ErrorResponse { RequestId = request.RequestId, Message = error });
    }
}

/// <summary>Handles <see cref="RewindSessionRequest" />.</summary>
internal sealed class RewindSessionRequestHandler(HarborDaemonOperations operations)
    : IRequestHandler<RewindSessionRequest>
{
    public async Task<HarborResponse> HandleAsync(
        RewindSessionRequest request,
        RequestContext context,
        CancellationToken ct)
    {
        Result<int> result = await operations
            .RewindSessionAsync(request.SessionId, request.MessageId, ct)
            .ConfigureAwait(false);
        return result.Match<HarborResponse>(
            removed => new OkResponse
            {
                RequestId = request.RequestId,
                Payload = WireCodec.SerializeDomain(removed, ct),
            },
            error => new ErrorResponse { RequestId = request.RequestId, Message = error });
    }
}

/// <summary>Handles <see cref="RetitleSessionRequest" />.</summary>
internal sealed class RetitleSessionRequestHandler(HarborDaemonOperations operations)
    : IRequestHandler<RetitleSessionRequest>
{
    public async Task<HarborResponse> HandleAsync(
        RetitleSessionRequest request,
        RequestContext context,
        CancellationToken ct)
    {
        Result<Session> result = await operations
            .RetitleSessionAsync(request.SessionId, request.Title, ct)
            .ConfigureAwait(false);
        return result.Match<HarborResponse>(
            session => new OkResponse
            {
                RequestId = request.RequestId,
                Payload = WireCodec.SerializeDomain(session, ct),
            },
            error => new ErrorResponse { RequestId = request.RequestId, Message = error });
    }
}

/// <summary>Handles <see cref="SearchSessionsRequest" />.</summary>
internal sealed class SearchSessionsRequestHandler(HarborDaemonOperations operations)
    : IRequestHandler<SearchSessionsRequest>
{
    public async Task<HarborResponse> HandleAsync(
        SearchSessionsRequest request,
        RequestContext context,
        CancellationToken ct)
    {
        Result<IReadOnlyList<Session>> result = await operations
            .SearchSessionsAsync(request.Query, request.Limit, request.ProjectId, ct)
            .ConfigureAwait(false);
        return result.Match<HarborResponse>(
            sessions => new OkResponse
            {
                RequestId = request.RequestId,
                Payload = WireCodec.SerializeDomain(sessions, ct),
            },
            error => new ErrorResponse { RequestId = request.RequestId, Message = error });
    }
}

/// <summary>Handles <see cref="GetTranscriptRequest" />.</summary>
internal sealed class GetTranscriptRequestHandler(HarborDaemonOperations operations)
    : IRequestHandler<GetTranscriptRequest>
{
    public async Task<HarborResponse> HandleAsync(
        GetTranscriptRequest request,
        RequestContext context,
        CancellationToken ct)
    {
        Result<SessionTranscriptResult> result = await operations
            .GetTranscriptAsync(request.SessionId, ct)
            .ConfigureAwait(false);
        return result.Match<HarborResponse>(
            transcript => new OkResponse
            {
                RequestId = request.RequestId,
                Payload = SessionTranscriptCodec.Serialize(transcript, ct),
            },
            error => new ErrorResponse { RequestId = request.RequestId, Message = error });
    }
}

// ── Settings / auth ──────────────────────────────────────────────────────────

/// <summary>Handles <see cref="GetSettingsRequest" />.</summary>
internal sealed class GetSettingsRequestHandler(HarborDaemonOperations operations)
    : IRequestHandler<GetSettingsRequest>
{
    public async Task<HarborResponse> HandleAsync(
        GetSettingsRequest request,
        RequestContext context,
        CancellationToken ct)
    {
        Result<HarborSettings> result = await operations.GetSettingsAsync(ct).ConfigureAwait(false);
        return result.Match<HarborResponse>(
            settings => new OkResponse
            {
                RequestId = request.RequestId,
                Payload = WireCodec.SerializeDomain(settings, ct),
            },
            error => new ErrorResponse { RequestId = request.RequestId, Message = error });
    }
}

/// <summary>Handles <see cref="UpdateSettingsRequest" />.</summary>
internal sealed class UpdateSettingsRequestHandler(HarborDaemonOperations operations)
    : IRequestHandler<UpdateSettingsRequest>
{
    public async Task<HarborResponse> HandleAsync(
        UpdateSettingsRequest request,
        RequestContext context,
        CancellationToken ct)
    {
        var patch = new HarborSettingsPatch(
            request.DefaultProvider,
            request.DefaultModel,
            request.DefaultAgent,
            request.OnboardingCompleted,
            request.StorageBackend,
            request.EnabledPlugins,
            request.EnabledSkills,
            request.PermissionsJson);
        Result<HarborSettings> result = await operations.UpdateSettingsAsync(patch, ct).ConfigureAwait(false);
        return result.Match<HarborResponse>(
            settings => new OkResponse
            {
                RequestId = request.RequestId,
                Payload = WireCodec.SerializeDomain(settings, ct),
            },
            error => new ErrorResponse { RequestId = request.RequestId, Message = error });
    }
}

/// <summary>Handles <see cref="GetAuthStatusRequest" />.</summary>
internal sealed class GetAuthStatusRequestHandler(HarborDaemonOperations operations)
    : IRequestHandler<GetAuthStatusRequest>
{
    public async Task<HarborResponse> HandleAsync(
        GetAuthStatusRequest request,
        RequestContext context,
        CancellationToken ct)
    {
        Result<AuthStatusSnapshot> result = await operations.GetAuthStatusAsync(ct).ConfigureAwait(false);
        return result.Match<HarborResponse>(
            snapshot => new OkResponse
            {
                RequestId = request.RequestId,
                Payload = AuthStatusCodec.Serialize(snapshot, ct),
            },
            error => new ErrorResponse { RequestId = request.RequestId, Message = error });
    }
}

/// <summary>Handles <see cref="SetProviderApiKeyRequest" /> without logging or echoing the key.</summary>
internal sealed class SetProviderApiKeyRequestHandler(HarborDaemonOperations operations)
    : IRequestHandler<SetProviderApiKeyRequest>
{
    public async Task<HarborResponse> HandleAsync(
        SetProviderApiKeyRequest request,
        RequestContext context,
        CancellationToken ct)
    {
        Result<ProviderAuthStatusInfo> result = await operations
            .SetProviderApiKeyAsync(request.ProviderId, request.ApiKey, ct)
            .ConfigureAwait(false);
        return result.Match<HarborResponse>(
            status => new OkResponse
            {
                RequestId = request.RequestId,
                Payload = WireCodec.SerializeDomain(status, ct),
            },
            error => new ErrorResponse { RequestId = request.RequestId, Message = error });
    }
}

/// <summary>Handles <see cref="ClearProviderApiKeyRequest" />.</summary>
internal sealed class ClearProviderApiKeyRequestHandler(HarborDaemonOperations operations)
    : IRequestHandler<ClearProviderApiKeyRequest>
{
    public async Task<HarborResponse> HandleAsync(
        ClearProviderApiKeyRequest request,
        RequestContext context,
        CancellationToken ct)
    {
        Result<ProviderAuthStatusInfo> result = await operations
            .ClearProviderApiKeyAsync(request.ProviderId, ct)
            .ConfigureAwait(false);
        return result.Match<HarborResponse>(
            status => new OkResponse
            {
                RequestId = request.RequestId,
                Payload = WireCodec.SerializeDomain(status, ct),
            },
            error => new ErrorResponse { RequestId = request.RequestId, Message = error });
    }
}

/// <summary>Handles <see cref="TestProviderRequest" />.</summary>
internal sealed class TestProviderRequestHandler(HarborDaemonOperations operations)
    : IRequestHandler<TestProviderRequest>
{
    public async Task<HarborResponse> HandleAsync(
        TestProviderRequest request,
        RequestContext context,
        CancellationToken ct)
    {
        Result<ProviderTestResult> result = await operations
            .TestProviderAsync(request.ProviderId, ct)
            .ConfigureAwait(false);
        return result.Match<HarborResponse>(
            test => new OkResponse
            {
                RequestId = request.RequestId,
                Payload = WireCodec.SerializeDomain(test, ct),
            },
            error => new ErrorResponse { RequestId = request.RequestId, Message = error });
    }
}

// ── Panel data ───────────────────────────────────────────────────────────────

/// <summary>Handles <see cref="GetPanelDataRequest" /> through the shared typed panel-data layer.</summary>
internal sealed class GetPanelDataRequestHandler(HarborDaemonOperations operations)
    : IRequestHandler<GetPanelDataRequest>
{
    public async Task<HarborResponse> HandleAsync(
        GetPanelDataRequest request,
        RequestContext context,
        CancellationToken ct)
    {
        var query = new PanelDataQuery(
            (PanelDataKind)request.Kind,
            request.SessionId,
            request.Path,
            request.Cursor,
            request.Limit,
            request.ArgsJson);
        Result<PanelDataResult> result = await operations.QueryPanelDataAsync(query, ct).ConfigureAwait(false);
        return result.Match<HarborResponse>(
            data => new OkResponse
            {
                RequestId = request.RequestId,
                Payload = WireCodec.SerializeDomain(data, ct),
            },
            error => new ErrorResponse { RequestId = request.RequestId, Message = error });
    }
}
