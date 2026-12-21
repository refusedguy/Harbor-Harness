using Harbor.Abstractions.Sessions;

namespace Harbor.Ipc.Protocol;

/// <summary>Handles <see cref="GetMessagesPageRequest" />.</summary>
internal sealed class GetMessagesPageRequestHandler(ISessionStore sessions)
    : IRequestHandler<GetMessagesPageRequest>
{
    public async Task<HarborResponse> HandleAsync(
        GetMessagesPageRequest request,
        RequestContext context,
        CancellationToken ct)
    {
        Result<SessionMessagePage> result;
        if (sessions is IPagedSessionStore paged)
        {
            result = await paged
                .GetMessagesPageAsync(request.SessionId, request.Limit, request.BeforeMessageId, ct)
                .ConfigureAwait(false);
        }
        else
        {
            result = await SliceFullHistoryAsync(sessions, request, ct).ConfigureAwait(false);
        }

        return result.IsSuccess
            ? new OkResponse
            {
                RequestId = request.RequestId,
                Payload = SessionMessagePageCodec.Serialize(result.Value, ct),
            }
            : new ErrorResponse { RequestId = request.RequestId, Message = result.Error };
    }

    private static async Task<Result<SessionMessagePage>> SliceFullHistoryAsync(
        ISessionStore sessions,
        GetMessagesPageRequest request,
        CancellationToken ct)
    {
        Result<IReadOnlyList<AgentMessage>> all = await sessions
            .GetMessagesAsync(request.SessionId, ct)
            .ConfigureAwait(false);
        if (all.IsFailure)
        {
            return all.ConvertFailure<SessionMessagePage>();
        }

        return MessagePageSlicer.Slice(all.Value, request.Limit, request.BeforeMessageId);
    }
}
