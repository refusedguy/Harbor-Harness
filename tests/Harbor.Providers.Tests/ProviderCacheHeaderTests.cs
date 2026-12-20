using System.Text.Json;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Providers;
using Harbor.Providers.Anthropic;
using Harbor.Providers.Ollama;
using Harbor.Providers.OpenAI;
using Harbor.Providers.OpenAiCompatible;
using Harbor.TestKit;
using Microsoft.Extensions.Logging.Abstractions;

namespace Harbor.Providers.Tests;

/// <summary>
///     Cache-key and session-affinity wiring: OpenAI native sends
///     <c>prompt_cache_key</c>; OpenAI-compatible/OpenRouter sends sticky
///     session headers; every provider forwards <c>ExtraHeaders</c>.
/// </summary>
public class ProviderCacheHeaderTests
{
    private static LlmRequest Request(
        string? affinity = null,
        IReadOnlyDictionary<string, string>? extraHeaders = null) =>
        new(
            Model: "gpt-4o",
            Messages: [LlmUserMessage.Text("hi")],
            SystemPrompt: "sys",
            Tools: [],
            ExtraHeaders: extraHeaders,
            SessionAffinity: affinity);

    private static string Body(HttpRequestMessage message) =>
        message.Content!.ReadAsStringAsync().GetAwaiter().GetResult();

    [Test]
    public async Task OpenAiChat_PromptCacheKey_IsSentWhenSessionAffinityIsPresent()
    {
        using HttpRequestMessage message = OpenAiRequestBuilder.BuildChatCompletionsRequest(
            Request("sess-123", new Dictionary<string, string> { ["X-Test"] = "1" }),
            "https://api.openai.com/v1",
            NullLogger.Instance);

        using JsonDocument parsed = JsonDocument.Parse(Body(message));
        await Assert.That(parsed.RootElement.GetProperty("prompt_cache_key").GetString()).IsEqualTo("sess-123");
        await Assert.That(message.Headers.GetValues("X-Test").Single()).IsEqualTo("1");
    }

    [Test]
    public async Task OpenAiResponses_PromptCacheKey_IsSentWhenSessionAffinityIsPresent()
    {
        using HttpRequestMessage message = OpenAiRequestBuilder.BuildResponsesRequest(
            Request("sess-123"),
            "https://api.openai.com/v1",
            NullLogger.Instance);

        using JsonDocument parsed = JsonDocument.Parse(Body(message));
        await Assert.That(parsed.RootElement.GetProperty("prompt_cache_key").GetString()).IsEqualTo("sess-123");
    }

    [Test]
    public async Task OpenAi_PromptCacheKey_IsOmittedWithoutAffinity_AndClampedTo64Chars()
    {
        using HttpRequestMessage without = OpenAiRequestBuilder.BuildChatCompletionsRequest(
            Request(), "https://api.openai.com/v1", NullLogger.Instance);
        using JsonDocument parsedWithout = JsonDocument.Parse(Body(without));
        await Assert.That(parsedWithout.RootElement.TryGetProperty("prompt_cache_key", out _)).IsFalse();

        string longAffinity = new('s', 100);
        using HttpRequestMessage withLong = OpenAiRequestBuilder.BuildChatCompletionsRequest(
            Request(longAffinity), "https://api.openai.com/v1", NullLogger.Instance);
        using JsonDocument parsedLong = JsonDocument.Parse(Body(withLong));
        await Assert.That(parsedLong.RootElement.GetProperty("prompt_cache_key").GetString()!.Length).IsEqualTo(64);
    }

    [Test]
    public async Task OpenAiCompatible_SessionAffinity_SendsStickyHeadersAndExtraHeaders()
    {
        var client = new OpenAiCompatibleLlmClient(
            new HttpClient(),
            new ProviderConfig { Id = "openrouter", BaseUrl = "http://stub" },
            new TestAuthResolver(),
            FakeModelCatalog.Instance,
            NullLogger<OpenAiCompatibleLlmClient>.Instance);

        using HttpRequestMessage message = client.BuildRequest(
            Request("sess-123", new Dictionary<string, string> { ["X-Test"] = "1" }),
            "test-key");

        await Assert.That(message.Headers.GetValues("X-Session-Id").Single()).IsEqualTo("sess-123");
        await Assert.That(message.Headers.GetValues("x-session-affinity").Single()).IsEqualTo("sess-123");
        await Assert.That(message.Headers.GetValues("X-Test").Single()).IsEqualTo("1");
        await Assert.That(message.Headers.Authorization!.ToString()).IsEqualTo("Bearer test-key");
    }

    [Test]
    public async Task Anthropic_And_Ollama_ForwardExtraHeaders()
    {
        var headers = new Dictionary<string, string> { ["X-Test"] = "1" };

        using HttpRequestMessage anthropic = AnthropicRequestBuilder.BuildRequest(
            Request(extraHeaders: headers), "https://api.anthropic.com/v1", "key", null, null);
        await Assert.That(anthropic.Headers.GetValues("X-Test").Single()).IsEqualTo("1");

        var ollama = new OllamaLlmClient(
            new HttpClient(),
            new OllamaConfig(),
            NullLogger<OllamaLlmClient>.Instance);
        using HttpRequestMessage ollamaMessage = ollama.BuildRequest(Request(extraHeaders: headers));
        await Assert.That(ollamaMessage.Headers.GetValues("X-Test").Single()).IsEqualTo("1");
    }
}
