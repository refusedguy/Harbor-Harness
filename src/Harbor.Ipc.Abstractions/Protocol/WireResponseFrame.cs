using System.Buffers;

namespace Harbor.Ipc.Protocol;

/// <summary>The tagged shape of one framed response payload.</summary>
public enum WireResponseKind
{
    /// <summary>An <see cref="OkResponse" />.</summary>
    Ok = 0,

    /// <summary>An <see cref="ErrorResponse" />.</summary>
    Error = 1,

    /// <summary>An <see cref="EventEnvelope" />.</summary>
    Event = 2,
}

/// <summary>
///     One decoded response frame whose binary payloads remain slices of the
///     pipe buffer. The caller must finish decoding before advancing the
///     <see cref="System.IO.Pipelines.PipeReader" /> past <see cref="Frame" />.
/// </summary>
/// <param name="Kind">The response union tag.</param>
/// <param name="RequestId">The request id echoed by the server.</param>
/// <param name="Frame">The full frame payload slice, for advancing the reader.</param>
/// <param name="Payload">The <c>Payload</c> or <c>EventBytes</c> slice, empty when absent.</param>
/// <param name="HasPayload">True when a binary payload field was present.</param>
/// <param name="ErrorMessage">The error message for an error response.</param>
/// <param name="Sequence">The event envelope sequence.</param>
/// <param name="TargetClientId">The event envelope target client id.</param>
public readonly record struct WireResponseFrame(
    WireResponseKind Kind,
    Guid RequestId,
    ReadOnlySequence<byte> Frame,
    ReadOnlySequence<byte> Payload,
    bool HasPayload,
    string? ErrorMessage,
    ulong Sequence,
    string? TargetClientId);
