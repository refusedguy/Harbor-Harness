extern alias CompatWire;

using System.Text;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Providers.OpenAI;
using TUnit.Assertions;
using CompatOpenAiWire = CompatWire::Harbor.Providers.Internal.OpenAiWire;

namespace Harbor.Providers.Tests;

/// <summary>
///     OpenAI and OpenRouter report cached prompt tokens inside
///     <c>prompt_tokens_details.cached_tokens</c> / <c>input_tokens_details.cached_tokens</c>.
///     Those tokens are included in the prompt total, so the parser maps them to
///     <c>Usage.CacheReadTokens</c> and subtracts them from billable input.
/// </summary>
public class CachedTokenParsingTests
{
    private static byte[] Utf8(string json) => Encoding.UTF8.GetBytes(json);

    private static Usage ParseOpenAiWireUsage(string json) =>
        CompatOpenAiWire.ParseChatChunk(Utf8(json), new Dictionary<int, string>())
            .OfType<StepFinishEvent>().Single().Usage!;

    private static Usage ParseResponsesUsage(string json) =>
        OpenAiResponsesMapper.MapResponsesChunk(Utf8(json))
            .OfType<StepFinishEvent>().Single().Usage!;

    [Test]
    public async Task OpenAiWire_CachedTokens_AreMappedAndSubtractedFromBillableInput()
    {
        Usage usage = ParseOpenAiWireUsage(
            """{"choices":[{"delta":{},"finish_reason":"stop"}],"usage":{"prompt_tokens":1000,"completion_tokens":100,"prompt_tokens_details":{"cached_tokens":800}}}""");

        await Assert.That(usage.InputTokens).IsEqualTo(200);
        await Assert.That(usage.OutputTokens).IsEqualTo(100);
        await Assert.That(usage.CacheReadTokens).IsEqualTo(800);
    }

    [Test]
    public async Task OpenAiWire_UsageOnlyChunk_CarriesCachedTokens()
    {
        Usage usage = ParseOpenAiWireUsage(
            """{"choices":[],"usage":{"prompt_tokens":1000,"completion_tokens":100,"prompt_tokens_details":{"cached_tokens":600}}}""");

        await Assert.That(usage.InputTokens).IsEqualTo(400);
        await Assert.That(usage.CacheReadTokens).IsEqualTo(600);
    }

    [Test]
    public async Task OpenAiWire_MissingCachedDetails_LeavesCacheReadNull()
    {
        Usage usage = ParseOpenAiWireUsage(
            """{"choices":[{"delta":{},"finish_reason":"stop"}],"usage":{"prompt_tokens":1000,"completion_tokens":100}}""");

        await Assert.That(usage.InputTokens).IsEqualTo(1000);
        await Assert.That(usage.CacheReadTokens).IsNull();
    }

    [Test]
    public async Task OpenAiWire_CachedTokensExceedingPrompt_ClampsBillableInputAtZero()
    {
        Usage usage = ParseOpenAiWireUsage(
            """{"choices":[{"delta":{},"finish_reason":"stop"}],"usage":{"prompt_tokens":100,"completion_tokens":10,"prompt_tokens_details":{"cached_tokens":150}}}""");

        await Assert.That(usage.InputTokens).IsEqualTo(0);
        await Assert.That(usage.CacheReadTokens).IsEqualTo(150);
    }

    [Test]
    public async Task Responses_CachedTokens_AreMappedAndSubtractedFromBillableInput()
    {
        Usage usage = ParseResponsesUsage(
            """{"type":"response.completed","response":{"usage":{"input_tokens":1000,"output_tokens":100,"input_tokens_details":{"cached_tokens":600}}}}""");

        await Assert.That(usage.InputTokens).IsEqualTo(400);
        await Assert.That(usage.OutputTokens).IsEqualTo(100);
        await Assert.That(usage.CacheReadTokens).IsEqualTo(600);
    }

    [Test]
    public async Task Responses_MissingCachedDetails_LeavesCacheReadNull()
    {
        Usage usage = ParseResponsesUsage(
            """{"type":"response.completed","response":{"usage":{"input_tokens":1000,"output_tokens":100}}}""");

        await Assert.That(usage.InputTokens).IsEqualTo(1000);
        await Assert.That(usage.CacheReadTokens).IsNull();
    }
}
