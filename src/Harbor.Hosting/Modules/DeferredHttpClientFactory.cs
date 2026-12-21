namespace Harbor.Hosting;

/// <summary>
///     An <see cref="IHttpClientFactory" /> handle that resolves its target from
///     the built host container on first use. The eager registry composition
///     needs a factory before the container exists; the deferred handle removes
///     the temporary bootstrap <see cref="IServiceProvider" /> while still
///     forwarding to the host's real named-client factory.
/// </summary>
internal sealed class DeferredHttpClientFactory : IHttpClientFactory
{
    private IHttpClientFactory? _inner;

    internal bool IsAttached => Volatile.Read(ref _inner) is not null;

    internal void Attach(IHttpClientFactory inner)
    {
        ArgumentNullException.ThrowIfNull(inner);
        if (Interlocked.CompareExchange(ref _inner, inner, null) is not null)
        {
            throw new InvalidOperationException(
                "The deferred IHttpClientFactory target was attached twice.");
        }
    }

    public HttpClient CreateClient(string name)
    {
        IHttpClientFactory? inner = Volatile.Read(ref _inner);
        if (inner is null)
        {
            throw new InvalidOperationException(
                "The deferred IHttpClientFactory was used before the host container was built.");
        }

        return inner.CreateClient(name);
    }
}
