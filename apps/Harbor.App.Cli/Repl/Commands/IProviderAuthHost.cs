namespace Harbor.App.Cli.Repl.Commands;

/// <summary>Host capability behind the provider auth modal (<c>/providers</c>, <c>/auth set</c>).</summary>
internal interface IProviderAuthHost
{
    /// <summary>
    ///     Loads provider statuses and opens the master-detail auth modal,
    ///     optionally preselecting <paramref name="providerId" />.
    /// </summary>
    Task OpenProviderAuthAsync(string? providerId, CancellationToken ct);
}
