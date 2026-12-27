using System.Text;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Tools;
using Harbor.Tui.CellForge.Widgets;

namespace Harbor.Tui.CellForge.Streaming;

/// <summary>
///     Per-message history replay walker: hands replayed messages to
///     <see cref="HistoryReplay"/>'s timeline emit path.
/// </summary>
internal sealed class HistoryVisitor(HistoryReplay replay) : AgentMessageVisitor<HistoryVisitor>
{
    public override HistoryVisitor Visit(UserMessage message)
    {
        replay.EmitBlock(new UserBlock(message.Content));
        return this;
    }

    public override HistoryVisitor Visit(AssistantMessage message)
    {
        var parts = new HistoryPartVisitor(replay);
        parts.Walk(message.Parts);
        parts.Flush();
        return this;
    }

    /// <summary>
    ///     Tool results are already in the transcript as their own tool lines
    ///     (see the live-render path); replaying them here would double them.
    ///     The old switch had no arm for this role — now it says so.
    /// </summary>
    public override HistoryVisitor Visit(ToolResultMessage message) => this;
}

/// <summary>
///     Per-part timeline shape for a replayed assistant turn. The commit
///     order — text block, then image cards, in part order — is what the
///     golden baselines lock in, and it is unchanged.
/// </summary>
internal sealed class HistoryPartVisitor(HistoryReplay replay) : ContentPartVisitor<HistoryPartVisitor>
{
    private readonly StringBuilder _text = new();

    /// <summary>Commits the trailing text block, if any is still buffered.</summary>
    internal void Flush()
    {
        if (_text.Length > 0)
        {
            replay.EmitBlock(new AssistantMarkdownBlock(_text.ToString(), replay.ModelHeader()));
        }
    }

    public override HistoryPartVisitor Visit(TextPart part)
    {
        _text.AppendLine(part.Text);
        return this;
    }

    public override HistoryPartVisitor Visit(FilePart part)
    {
        string mime = part.MimeType;
        if (!MimeTypes.IsImage(mime))
        {
            // Non-image files have no timeline card; the old switch skipped
            // them here too. Explicit so a new kind cannot ride along.
            return this;
        }

        // Порядок карточек = порядку частей: накопленный
        // текст коммитится перед изображением.
        if (_text.Length > 0)
        {
            replay.EmitBlock(new AssistantMarkdownBlock(_text.ToString(), replay.ModelHeader()));
            _text.Clear();
        }

        bool graphics = replay.Panel.Timeline.InlineImages is { Enabled: true };
        replay.EmitBlock(new ImageBlock(part.Path, mime, part.SizeBytes, part.Data, graphics));
        if (part.Data is { Length: > 0 })
        {
            replay.Images.QueuePendingImage(part.Path, mime, part.Data);
        }

        return this;
    }

    /// <summary>
    ///     Reasoning and tool calls are streamed live as their own blocks, so
    ///     the replayed history stays text + image only. The old switch had no
    ///     arms for them at all.
    /// </summary>
    public override HistoryPartVisitor Visit(ThinkingPart part) => this;

    /// <inheritdoc cref="Visit(ThinkingPart)" />
    public override HistoryPartVisitor Visit(ToolCallPart part) => this;
}
