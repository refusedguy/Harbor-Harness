namespace Harbor.Ipc.Protocol;

/// <summary>
///     Fail-closed handler for a tagged request whose daemon operation is not
///     wired in this contract slice. It answers with a stable
///     <see cref="HarborClientErrors.Unsupported" /> error that names only the
///     request type — never the payload or any key it may carry.
/// </summary>
internal sealed class UnsupportedRequestHandler<TRequest> : IRequestHandler<TRequest>
    where TRequest : HarborRequest
{
    public Task<HarborResponse> HandleAsync(
        TRequest request,
        RequestContext context,
        CancellationToken ct)
    {
        string message = $"{HarborClientErrors.Unsupported}:{typeof(TRequest).Name}: not wired in this build.";
        return Task.FromResult<HarborResponse>(new ErrorResponse
        {
            RequestId = request.RequestId,
            Message = message,
        });
    }
}
