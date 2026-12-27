using MessagePack;
using SerializerFoundation;

namespace Harbor.Ipc.Protocol;

/// <summary>
///     Explicit AOT-safe MessagePack encoding for <see cref="QuestionReply" />,
///     carried as <see cref="RespondQuestionRequest.ReplyBytes" />.
/// </summary>
public static class QuestionReplyCodec
{
    /// <summary>Serialize a question reply to its typed payload bytes.</summary>
    public static byte[] Serialize(QuestionReply reply, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(reply);
        ct.ThrowIfCancellationRequested();

        using var output = new PooledSequenceBufferWriter();
        var buffer = new BufferWriterWriteBuffer(output);
        try
        {
            buffer.WriteArrayHeader(4);
            DomainWire.WriteString(ref buffer, reply.SessionId);
            DomainWire.WriteString(ref buffer, reply.RequestId);
            buffer.WriteBoolean(reply.Aborted);
            buffer.WriteArrayHeader(reply.Answers.Count);
            for (int i = 0; i < reply.Answers.Count; i++)
            {
                QuestionReplyAnswer answer = reply.Answers[i];
                buffer.WriteArrayHeader(3);
                DomainWire.WriteString(ref buffer, answer.Id);
                buffer.WriteArrayHeader(answer.Selected.Count);
                for (int s = 0; s < answer.Selected.Count; s++)
                {
                    DomainWire.WriteString(ref buffer, answer.Selected[s]);
                }

                DomainWire.WriteString(ref buffer, answer.Custom);
            }

            buffer.Flush();
            return output.Materialize();
        }
        finally
        {
            buffer.Dispose();
        }
    }

    /// <summary>Decode a question reply produced by <see cref="Serialize" />.</summary>
    public static QuestionReply? Deserialize(byte[]? bytes, CancellationToken ct = default)
    {
        if (bytes is null || bytes.Length == 0)
        {
            return null;
        }

        ct.ThrowIfCancellationRequested();
        var reader = new ReadOnlySpanReadBuffer(bytes);
        try
        {
            int fields = reader.ReadArrayHeader();
            if (fields != 4)
            {
                throw new MessagePackSerializationException(
                    $"QuestionReply payload expects 4 fields, found {fields}.");
            }

            string sessionId = DomainWire.ReadString(ref reader) ?? string.Empty;
            string requestId = DomainWire.ReadString(ref reader) ?? string.Empty;
            bool aborted = reader.ReadBoolean();
            int answerCount = reader.ReadArrayHeader();
            var answers = new List<QuestionReplyAnswer>(answerCount);
            for (int i = 0; i < answerCount; i++)
            {
                int answerFields = reader.ReadArrayHeader();
                if (answerFields != 3)
                {
                    throw new MessagePackSerializationException(
                        $"QuestionReplyAnswer payload expects 3 fields, found {answerFields}.");
                }

                string id = DomainWire.ReadString(ref reader) ?? string.Empty;
                int selectedCount = reader.ReadArrayHeader();
                var selected = new string[selectedCount];
                for (int s = 0; s < selectedCount; s++)
                {
                    selected[s] = DomainWire.ReadString(ref reader) ?? string.Empty;
                }

                string? custom = DomainWire.ReadString(ref reader);
                answers.Add(new QuestionReplyAnswer(id, selected, custom));
            }

            return new QuestionReply(sessionId, requestId, answers, aborted);
        }
        finally
        {
            reader.Dispose();
        }
    }
}
