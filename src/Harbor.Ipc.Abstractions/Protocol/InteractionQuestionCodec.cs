using MessagePack;
using SerializerFoundation;

namespace Harbor.Ipc.Protocol;

/// <summary>
///     Explicit AOT-safe MessagePack encoding for the interaction question list
///     embedded in <see cref="HarborEventInteractionRequested" />.
/// </summary>
internal static class InteractionQuestionCodec
{
    internal static byte[] Serialize(IReadOnlyList<InteractionQuestion> questions)
    {
        ArgumentNullException.ThrowIfNull(questions);

        using var output = new PooledSequenceBufferWriter();
        var buffer = new BufferWriterWriteBuffer(output);
        try
        {
            WriteQuestions(ref buffer, questions);
            buffer.Flush();
            return output.Materialize();
        }
        finally
        {
            buffer.Dispose();
        }
    }

    internal static InteractionQuestion[] Deserialize(byte[]? bytes)
    {
        if (bytes is null || bytes.Length == 0)
        {
            return Array.Empty<InteractionQuestion>();
        }

        var reader = new ReadOnlySpanReadBuffer(bytes);
        try
        {
            int count = reader.ReadArrayHeader();
            var questions = new InteractionQuestion[count];
            for (int i = 0; i < count; i++)
            {
                questions[i] = ReadQuestion(ref reader);
            }

            return questions;
        }
        finally
        {
            reader.Dispose();
        }
    }

    private static void WriteQuestions<TWriteBuffer>(
        ref TWriteBuffer writer,
        IReadOnlyList<InteractionQuestion> questions)
        where TWriteBuffer : struct, IWriteBuffer, allows ref struct
    {
        writer.WriteArrayHeader(questions.Count);
        for (int i = 0; i < questions.Count; i++)
        {
            InteractionQuestion question = questions[i];
            writer.WriteArrayHeader(5);
            DomainWire.WriteString(ref writer, question.Id);
            DomainWire.WriteString(ref writer, question.Question);
            DomainWire.WriteString(ref writer, question.Header);
            if (question.Options is null)
            {
                writer.WriteNil();
            }
            else
            {
                writer.WriteArrayHeader(question.Options.Count);
                for (int o = 0; o < question.Options.Count; o++)
                {
                    InteractionQuestionOption option = question.Options[o];
                    writer.WriteArrayHeader(2);
                    DomainWire.WriteString(ref writer, option.Label);
                    DomainWire.WriteString(ref writer, option.Description);
                }
            }

            writer.WriteBoolean(question.MultiSelect);
        }
    }

    private static InteractionQuestion ReadQuestion<TReadBuffer>(ref TReadBuffer reader)
        where TReadBuffer : struct, IReadBuffer, allows ref struct
    {
        int fields = reader.ReadArrayHeader();
        if (fields != 5)
        {
            throw new MessagePackSerializationException(
                $"InteractionQuestion payload expects 5 fields, found {fields}.");
        }

        string id = DomainWire.ReadString(ref reader) ?? string.Empty;
        string question = DomainWire.ReadString(ref reader) ?? string.Empty;
        string? header = DomainWire.ReadString(ref reader);
        IReadOnlyList<InteractionQuestionOption>? options = null;
        if (!reader.TryReadNil())
        {
            int optionCount = reader.ReadArrayHeader();
            var list = new InteractionQuestionOption[optionCount];
            for (int i = 0; i < optionCount; i++)
            {
                int optionFields = reader.ReadArrayHeader();
                if (optionFields != 2)
                {
                    throw new MessagePackSerializationException(
                        $"InteractionQuestionOption payload expects 2 fields, found {optionFields}.");
                }

                string label = DomainWire.ReadString(ref reader) ?? string.Empty;
                string? description = DomainWire.ReadString(ref reader);
                list[i] = new InteractionQuestionOption(label, description);
            }

            options = list;
        }

        bool multiSelect = reader.ReadBoolean();
        return new InteractionQuestion(id, question, header, options, multiSelect);
    }
}
