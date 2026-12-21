using CSharpFunctionalExtensions;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Sessions;

namespace Harbor.Ipc.Protocol;

/// <summary>
///     Tail-anchored slice over an already-materialized message surface. Used by
///     stores/clients that do not implement server-side paging, so the fallback
///     page shape stays identical everywhere.
/// </summary>
public static class MessagePageSlicer
{
    /// <summary>Slice one page ending at the tail or just before <paramref name="beforeMessageId" />.</summary>
    public static Result<SessionMessagePage> Slice(
        IReadOnlyList<AgentMessage> messages,
        int limit,
        string? beforeMessageId = null)
    {
        if (limit <= 0)
        {
            return Result.Failure<SessionMessagePage>("Page limit must be greater than zero.");
        }

        int end = messages.Count;
        if (!string.IsNullOrEmpty(beforeMessageId))
        {
            int index = -1;
            for (int i = 0; i < messages.Count; i++)
            {
                if (string.Equals(messages[i].Id, beforeMessageId, StringComparison.Ordinal))
                {
                    index = i;
                    break;
                }
            }

            if (index < 0)
            {
                return Result.Failure<SessionMessagePage>(
                    $"Message '{beforeMessageId}' not found in the session surface.");
            }

            end = index;
        }

        int start = Math.Max(0, end - limit);
        var page = new AgentMessage[end - start];
        for (int i = 0; i < page.Length; i++)
        {
            page[i] = messages[start + i];
        }

        return Result.Success(new SessionMessagePage(
            page,
            HasEarlier: start > 0,
            NextCursor: page.Length > 0 ? page[0].Id : null));
    }
}
