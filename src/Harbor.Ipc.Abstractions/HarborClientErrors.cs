using CSharpFunctionalExtensions;

namespace Harbor.Ipc;

/// <summary>
///     Stable error codes and fail-closed helpers shared by the
///     <see cref="IHarborClient" /> role contracts.
/// </summary>
public static class HarborClientErrors
{
    /// <summary>The request is part of the wire contract but not wired in this build/client.</summary>
    public const string Unsupported = "UNSUPPORTED";

    /// <summary>The session is leased by another client.</summary>
    public const string SessionBusy = "SESSION_BUSY";

    /// <summary>The session has no active run to steer or abort.</summary>
    public const string SessionNotActive = "SESSION_NOT_ACTIVE";

    /// <summary>The request payload or arguments are invalid.</summary>
    public const string InvalidRequest = "INVALID_REQUEST";

    /// <summary>The approval or question reply does not match a live interaction.</summary>
    public const string StaleInteraction = "STALE_INTERACTION";

    /// <summary>No human/interaction channel can answer.</summary>
    public const string Unavailable = "UNAVAILABLE";

    /// <summary>Build the stable unsupported error message for a feature.</summary>
    public static string UnsupportedMessage(string feature) =>
        $"{Unsupported}: {feature} is not wired for this client.";

    /// <summary>Build a failed <see cref="Result{T}" /> for a not-yet-wired role operation.</summary>
    public static Result<T> UnsupportedResult<T>(string feature) =>
        Result.Failure<T>(UnsupportedMessage(feature));

    /// <summary>Build a failed <see cref="Result" /> for a not-yet-wired role operation.</summary>
    public static Result UnsupportedResult(string feature) =>
        Result.Failure(UnsupportedMessage(feature));

    /// <summary>Build a failed task for a not-yet-wired role operation.</summary>
    public static Task<Result<T>> UnsupportedAsync<T>(string feature) =>
        Task.FromResult(UnsupportedResult<T>(feature));

    /// <summary>Build a failed task for a not-yet-wired role operation.</summary>
    public static Task<Result> UnsupportedAsync(string feature) =>
        Task.FromResult(UnsupportedResult(feature));
}
