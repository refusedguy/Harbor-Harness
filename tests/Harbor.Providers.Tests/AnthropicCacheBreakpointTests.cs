using System.Net;
using System.Text.Json;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Providers;
using Harbor.Providers.Anthropic;
using Harbor.Providers.Internal;
using Harbor.TestKit;
using Microsoft.Extensions.Logging.Abstractions;

namespace Harbor.Providers.Tests;

/// <summary>
///     Anthropic prompt-cache breakpoints: last tool, static system block, and
///     the last message content block, capped at Anthropic's four-marker limit.
/// </summary>
public class AnthropicCacheBreakpointTests
{
    private static readonly JsonDocument Schema = JsonDocument.Parse("{}");

    private static ToolDefinition Tool(string name) => new(name, "tool", Schema);

    private static LlmRequest Request(
        IReadOnlyList<LlmMessage>? messages = null,
        string system = "sys",
        IReadOnlyList<ToolDefinition>? tools = null,
        CacheStrategy cache = CacheStrategy.Ephemeral) =>
        new(
            Model: "claude-opus-4",
            Messages: messages ?? [LlmUserMessage.Text("hi")],
            SystemPrompt: system,
            Tools: tools ?? [],
            CacheStrategy: cache);

    private static string Body(LlmRequest request, string? cacheTtl = null) =>
        AnthropicRequestBuilder.BuildRequest(
                request, "https://api.anthropic.com/v1", "key", null, null, cacheTtl)
            .Content!.ReadAsStringAsync().GetAwaiter().GetResult();

    private static int CountCacheControls(JsonElement element)
    {
        int count = 0;
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty property in element.EnumerateObject())
            {
                if (property.NameEquals("cache_control"))
                {
                    count++;
                }

                count += CountCacheControls(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in element.EnumerateArray())
            {
                count += CountCacheControls(item);
            }
        }

        return count;
    }

    [Test]
    public async Task Ephemeral_Cache_MarksLastToolSystemAndLastTextMessage()
    {
        using var arguments = JsonDocument.Parse("""{"path":"a.txt"}""");
        var request = Request(
            messages:
            [
                LlmUserMessage.Text("first"),
                new LlmAssistantMessage([new LlmToolCallBlock("call_1", "read", arguments.RootElement)]),
                LlmUserMessage.Text("last")
            ],
            tools: [Tool("a"), Tool("b")]);

        using JsonDocument parsed = JsonDocument.Parse(Body(request));
        JsonElement root = parsed.RootElement;

        JsonElement[] tools = [.. root.GetProperty("tools").EnumerateArray()];
        await Assert.That(tools[0].TryGetProperty("cache_control", out _)).IsFalse();
        await Assert.That(tools[1].GetProperty("cache_control").GetProperty("type").GetString()).IsEqualTo("ephemeral");
        await Assert.That(tools[1].GetProperty("cache_control").GetProperty("ttl").GetString()).IsEqualTo("1h");

        JsonElement system = root.GetProperty("system")[0];
        await Assert.That(system.GetProperty("cache_control").GetProperty("type").GetString()).IsEqualTo("ephemeral");

        JsonElement[] messages = [.. root.GetProperty("messages").EnumerateArray()];
        await Assert.That(messages[0].GetProperty("content").ValueKind).IsEqualTo(JsonValueKind.String);
        await Assert.That(messages[1].GetProperty("content")[0].TryGetProperty("cache_control", out _)).IsFalse();
        JsonElement lastContent = messages[2].GetProperty("content");
        await Assert.That(lastContent.ValueKind).IsEqualTo(JsonValueKind.Array)
            .Because("a single text block needs the array form to carry cache_control");
        await Assert.That(lastContent[0].GetProperty("cache_control").GetProperty("type").GetString()).IsEqualTo("ephemeral");
        await Assert.That(CountCacheControls(root)).IsEqualTo(3);
    }

    [Test]
    public async Task Ephemeral_Cache_MarksLastToolResultBlock()
    {
        var request = Request(
            messages:
            [
                LlmUserMessage.Text("run"),
                new LlmToolResultMessage("call_1", "read", "output", IsError: false)
            ]);

        using JsonDocument parsed = JsonDocument.Parse(Body(request));
        JsonElement last = parsed.RootElement.GetProperty("messages")[1].GetProperty("content")[0];

        await Assert.That(last.GetProperty("type").GetString()).IsEqualTo("tool_result");
        await Assert.That(last.GetProperty("cache_control").GetProperty("type").GetString()).IsEqualTo("ephemeral");
    }

    [Test]
    public async Task Ephemeral_Cache_NeverExceedsFourMarkers()
    {
        var messages = new List<LlmMessage>();
        for (int i = 0; i < 12; i++)
        {
            messages.Add(LlmUserMessage.Text($"message {i}"));
        }

        var tools = new List<ToolDefinition>();
        for (int i = 0; i < 8; i++)
        {
            tools.Add(Tool($"tool_{i}"));
        }

        var request = Request(
            messages: messages,
            system: "static\u001E## Project Context\n\ndynamic",
            tools: tools);

        using JsonDocument parsed = JsonDocument.Parse(Body(request));
        int markers = CountCacheControls(parsed.RootElement);

        await Assert.That(markers).IsLessThanOrEqualTo(4)
            .Because("Anthropic rejects a request with more than four cache_control markers");
        await Assert.That(markers).IsEqualTo(3);
    }

    [Test]
    public async Task CacheTtl_DefaultIsOneHour_AndConfigurable()
    {
        using JsonDocument defaultParsed = JsonDocument.Parse(Body(Request()));
        await Assert.That(defaultParsed.RootElement.GetProperty("system")[0]
                .GetProperty("cache_control").GetProperty("ttl").GetString())
            .IsEqualTo("1h");

        using JsonDocument customParsed = JsonDocument.Parse(Body(Request(), cacheTtl: "5m"));
        await Assert.That(customParsed.RootElement.GetProperty("system")[0]
                .GetProperty("cache_control").GetProperty("ttl").GetString())
            .IsEqualTo("5m");
    }

    [Test]
    public async Task AnthropicClient_BuildRequest_UsesConfiguredCacheTtl()
    {
        var client = new AnthropicLlmClient(
            new HttpClient(new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK))),
            new AnthropicConfig { BaseUrl = "https://api.anthropic.com/v1", CacheTtl = "5m" },
            new TestAuthResolver("key"),
            new ConfiguredModelCatalog(Array.Empty<ModelInfo>()),
            NullLogger<AnthropicLlmClient>.Instance);

        using HttpRequestMessage message = client.BuildRequest(Request(), "key");
        string body = await message.Content!.ReadAsStringAsync();
        using JsonDocument parsed = JsonDocument.Parse(body);

        await Assert.That(parsed.RootElement.GetProperty("system")[0]
                .GetProperty("cache_control").GetProperty("ttl").GetString())
            .IsEqualTo("5m");
    }
}
