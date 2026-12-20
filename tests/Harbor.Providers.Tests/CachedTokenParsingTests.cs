extern alias CompatWire;

using System.Text;
using Harbor.Abstractions.Events;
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

    [Test]
    public async Task OpenAiWire_CachedTokens_AreMappedAndSubtractedFromBillableInput()
    {
        var events = CompatOpenAiWire.ParseChatChunk(
            Utf8("""{"choices":[{"delta":{},"finish_reason":"stop"}],"usage":{"prompt_tokens":1000,"completion_tokens":100,"prompt_tokens_details":{"cached_tokens":800}}}"""),
            new Dictionary<int, string>());

        var usage = events.OfType<StepFinishEvent>().Single().Usage!;
        await Assert.That(usage.InputTokens).IsEqualTo(200);
        await Assert.That(usage.OutputTokens).IsEqualTo(100);
        await Assert.That(usage.CacheReadTokens).IsEqualTo(800);
    }

    [Test]
    public async Task OpenAiWire_UsageOnlyChunk_CarriesCachedTokens()
    {
        var events = CompatOpenAiWire.ParseChatChunk(
            Utf8("""{"choices":[],"usage":{"prompt_tokens":1000,"completion_tokens":100,"prompt_tokens_details":{"cached_tokens":600}}}"""),
            new Dictionary<int, string>());

        var usage = events.OfType<StepFinishEvent>().Single().Usage!;
        await Assert.That(usage.InputTokens).IsEqualTo(400);
        await Assert.That(usage.CacheReadTokens).IsEqualTo(600);
    }

    [Test]
    public async Task OpenAiWire_MissingCachedDetails_LeavesCacheReadNull()
    {
        var events = CompatOpenAiWire.ParseChatChunk(
            Utf8("""{"choices":[{"delta":{},"finish_reason":"stop"}],"usage":{"prompt_tokens":1000,"completion_tokens":100}}"""),
            new Dictionary<int, string>());

        var usage = events.OfType<StepFinishEvent>().Single().Usage!;
        await Assert.That(usage.InputTokens).IsEqualTo(1000);
        await Assert.That(usage.CacheReadTokens).IsNull();
    }

    [Test]
    public async Task OpenAiWire_CachedTokensExceedingPrompt_ClampsBillableInputAtZero()
    {
        var events = CompatOpenAiWire.ParseChatChunk(
            Utf8("""{"choices":[{"delta":{},"finish_reason":"stop"}],"usage":{"prompt_tokens":100,"completion_tokens":10,"prompt_tokens_details":{"cached_tokens":150}}}"""),
            new Dictionary<int, string>());

        var usage = events.OfType<StepFinishEvent>().Single().Usage!;
        await Assert.That(usage.InputTokens).IsEqualTo(0);
        await Assert.That(usage.CacheReadTokens).IsEqualTo(150);
    }

    [Test]
    public async Task Responses_CachedTokens_AreMappedAndSubtractedFromBillableInput()
    {
        var events = OpenAiResponsesMapper.MapResponsesChunk(
            Utf8("""{"type":"response.completed","response":{"usage":{"input_tokens":1000,"output_tokens":100,"input_tokens_details":{"cached_tokens":600}}}}"""));

        var usage = events.OfType<StepFinishEvent>().Single().Usage!;
        await Assert.That(usage.InputTokens).IsEqualTo(400);
        await Assert.That(usage.OutputTokens).IsEqualTo(100);
        await Assert.That(usage.CacheReadTokens).IsEqualTo(600);
    }

    [Test]
    public async Task Responses_MissingCachedDetails_LeavesCacheReadNull()
    {
        var events = OpenAiResponsesMapper.MapResponsesChunk(
            Utf8("""{"type":"response.completed","response":{"usage":{"input_tokens":1000,"output_tokens":100}}}"""));

        var usage = events.OfType<StepFinishEvent>().Single().Usage!;
        await Assert.That(usage.InputTokens).IsEqualTo(1000);
        await Assert.That(usage.CacheReadTokens).IsNull();
    }
}
