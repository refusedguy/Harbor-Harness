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
///     The prompt builder separates the stable static prefix from the trailing
///     dynamic project context with a separator character. Providers must split
///     on it so the separator never reaches the model and the static prefix stays
///     in its own cacheable block/message.
/// </summary>
public class SystemPromptSplitWireTests
{
    private const char Separator = '\u001E';
    private static readonly string SplitSystem = "static prefix" + Separator + "## Project Context\n\ndynamic";

    private static LlmRequest Request(CacheStrategy cache = CacheStrategy.None) =>
        new(
            Model: "gpt-4o",
            Messages: [LlmUserMessage.Text("hi")],
            SystemPrompt: SplitSystem,
            Tools: [],
            CacheStrategy: cache);

    private static string Body(HttpRequestMessage message) =>
        message.Content!.ReadAsStringAsync().GetAwaiter().GetResult();

    [Test]
    public async Task Anthropic_SplitSystem_EmitsStaticAndDynamicBlocksWithoutTheSeparator()
    {
        string body = Body(AnthropicRequestBuilder.BuildRequest(
            Request(CacheStrategy.Ephemeral), "https://api.anthropic.com/v1", "key", null, null));

        using JsonDocument parsed = JsonDocument.Parse(body);
        JsonElement[] blocks = [.. parsed.RootElement.GetProperty("system").EnumerateArray()];

        await Assert.That(blocks.Length).IsEqualTo(2);
        await Assert.That(blocks[0].GetProperty("text").GetString()).IsEqualTo("static prefix");
        await Assert.That(blocks[0].TryGetProperty("cache_control", out _)).IsTrue();
        await Assert.That(blocks[1].GetProperty("text").GetString()).Contains("## Project Context");
        await Assert.That(blocks[1].TryGetProperty("cache_control", out _)).IsFalse();
        await Assert.That(body.Contains(Separator)).IsFalse();
    }

    [Test]
    public async Task OpenAiChatAndResponses_SplitSystem_EmitsTwoSystemMessages()
    {
        string chatBody = Body(OpenAiRequestBuilder.BuildChatCompletionsRequest(
            Request(), "https://api.openai.com/v1", NullLogger.Instance));
        string responsesBody = Body(OpenAiRequestBuilder.BuildResponsesRequest(
            Request(), "https://api.openai.com/v1", NullLogger.Instance));

        using JsonDocument chatParsed = JsonDocument.Parse(chatBody);
        JsonElement[] chatMessages = [.. chatParsed.RootElement.GetProperty("messages").EnumerateArray()];
        using JsonDocument responsesParsed = JsonDocument.Parse(responsesBody);
        JsonElement[] responsesInput = [.. responsesParsed.RootElement.GetProperty("input").EnumerateArray()];

        await Assert.That(chatMessages[0].GetProperty("role").GetString()).IsEqualTo("system");
        await Assert.That(chatMessages[0].GetProperty("content").GetString()).IsEqualTo("static prefix");
        await Assert.That(chatMessages[1].GetProperty("role").GetString()).IsEqualTo("system");
        await Assert.That(chatMessages[1].GetProperty("content").GetString()).Contains("## Project Context");
        await Assert.That(responsesInput[0].GetProperty("role").GetString()).IsEqualTo("system");
        await Assert.That(responsesInput[0].GetProperty("content").GetString()).IsEqualTo("static prefix");
        await Assert.That(responsesInput[1].GetProperty("role").GetString()).IsEqualTo("system");
        await Assert.That(responsesInput[1].GetProperty("content").GetString()).Contains("## Project Context");
        await Assert.That(chatBody.Contains(Separator)).IsFalse();
        await Assert.That(responsesBody.Contains(Separator)).IsFalse();
    }

    [Test]
    public async Task OpenAiCompatible_SplitSystem_EmitsTwoSystemMessages()
    {
        var client = new OpenAiCompatibleLlmClient(
            new HttpClient(),
            new ProviderConfig { Id = "stub", BaseUrl = "http://stub" },
            new TestAuthResolver(),
            FakeModelCatalog.Instance,
            NullLogger<OpenAiCompatibleLlmClient>.Instance);

        string body = Body(client.BuildRequest(Request(), "test-key"));

        using JsonDocument parsed = JsonDocument.Parse(body);
        JsonElement[] messages = [.. parsed.RootElement.GetProperty("messages").EnumerateArray()];

        await Assert.That(messages[0].GetProperty("content").GetString()).IsEqualTo("static prefix");
        await Assert.That(messages[1].GetProperty("content").GetString()).Contains("## Project Context");
        await Assert.That(body.Contains(Separator)).IsFalse();
    }

    [Test]
    public async Task Ollama_SplitSystem_EmitsTwoSystemMessages()
    {
        var client = new OllamaLlmClient(
            new HttpClient(),
            new OllamaConfig(),
            NullLogger<OllamaLlmClient>.Instance);

        string body = Body(client.BuildRequest(Request()));

        using JsonDocument parsed = JsonDocument.Parse(body);
        JsonElement[] messages = [.. parsed.RootElement.GetProperty("messages").EnumerateArray()];

        await Assert.That(messages[0].GetProperty("content").GetString()).IsEqualTo("static prefix");
        await Assert.That(messages[1].GetProperty("content").GetString()).Contains("## Project Context");
        await Assert.That(body.Contains(Separator)).IsFalse();
    }
}
