// JsonlSessionWritePolicy.cs — the JSONL store's write-side scrub and spill
// policy (#1740, #1513, WP10a).
//
// Owns the tier, the scrubber and the tool-output spill budget. Every writer
// (messages, headers, feedback, goals, compaction errors) asks this owner for
// the bytes-to-disk transform, so the keyless-tier boundary lives in one place.

using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Tools;

namespace Harbor.Storage.Jsonl;

/// <summary>
///     The write transform of one <see cref="JsonlSessionStore" />: header
///     tier marker, keyless-tier scrubbing and oversized tool-result spill.
/// </summary>
internal sealed class JsonlSessionWritePolicy
{
    private readonly SessionLogTier _tier;
    private readonly SecretRedactor _redactor;
    private readonly IToolOutputSpillStore? _spillStore;
    private readonly int _spillMaxChars;

    internal JsonlSessionWritePolicy(
        SessionLogTier tier,
        IReadOnlyCollection<string>? literalSecrets,
        IToolOutputSpillStore? spillStore,
        int spillMaxChars)
    {
        _tier = tier;
        _redactor = new SecretRedactor(literalSecrets);
        _spillStore = spillStore;
        _spillMaxChars = Math.Max(0, spillMaxChars);
    }

    /// <summary>
    ///     The spill store read paths hydrate from; null when spill storage is
    ///     disabled for this store.
    /// </summary>
    internal IToolOutputSpillStore? SpillStore => _spillStore;

    /// <summary>
    ///     The marker the header carries for this store's tier, or null for
    ///     the local tier — whose header keeps the bytes it always had.
    /// </summary>
    internal string? TierMarker() =>
        _tier == SessionLogTier.Keyless ? SessionLogTierMarkers.Keyless : null;

    /// <summary>
    ///     The message to write. In the keyless tier the text-bearing fields
    ///     are scrubbed HERE, on the way out, so the agent keeps working with
    ///     the real text in memory and only the file changes (#1740).
    /// </summary>
    internal AgentMessage ForWrite(AgentMessage message) =>
        _tier == SessionLogTier.Keyless ? _redactor.Scrub(message) : message;

    /// <summary>
    ///     Persist an oversized tool output once in the spill store and keep a
    ///     preview plus the spill locator in the session line. The full text is
    ///     hydrated back on read, so replay/UI semantics stay unchanged while
    ///     the session file no longer duplicates the spill bytes.
    /// </summary>
    internal AgentMessage PrepareForStorage(string sessionId, AgentMessage message)
    {
        if (_spillStore is null || ToolOutputSpillPolicy.IsPruneDisabled
            || message is not ToolResultMessage toolResult)
        {
            return message;
        }

        ToolResultEntry[]? entries = null;
        IReadOnlyList<ToolResultEntry> results = toolResult.Results;
        for (int i = 0; i < results.Count; i++)
        {
            ToolResultEntry entry = results[i];
            if (entry.SpillPath is not null
                || entry.Output.Length <= _spillMaxChars
                || string.Equals(entry.ToolName, WellKnownTools.SpillRead.Value, StringComparison.Ordinal))
            {
                continue;
            }

            Result<ToolOutputSpill> spilled = _spillStore.Spill(sessionId, entry.ToolCallId, entry.Output);
            if (spilled.IsSuccess)
            {
                entries ??= results.ToArray();
                entries[i] = entry with
                {
                    Output = ToolOutputSpillPolicy.FormatPreview(entry.Output, spilled.Value, _spillMaxChars),
                    SpillPath = spilled.Value.Path,
                };
            }
        }

        return entries is null ? message : toolResult with { Results = entries };
    }

    /// <summary>
    ///     The text to write, scrubbed in the keyless tier (#1740). The title
    ///     of a session is written by the caller and can be anything the
    ///     conversation was about, so it is scrubbed like every other
    ///     text-bearing field.
    /// </summary>
    internal string ScrubTextForWrite(string text) =>
        _tier == SessionLogTier.Keyless ? _redactor.ScrubText(text) : text;

    /// <summary>
    ///     The optional text to write, scrubbed in the keyless tier (#1740).
    /// </summary>
    internal string? ScrubOptionalTextForWrite(string? text) =>
        text is null ? null : ScrubTextForWrite(text);
}
