using System.Text.Json;
using Harbor.Tools.Mcp;

namespace Harbor.Tools.Builtin.Tests;

/// <summary>
///     #2661 slice 1 — MCP client capability envelopes: the initialize
///     envelope declares roots.listChanged + elicitation, the initialized
///     frame is a method-only notification, and roots/list results use file
///     URIs.
/// </summary>
[NotInParallel("process-spawn")]
public class McpClientCapabilitiesTests
{
    [Test]
    public async Task InitializeParams_DeclaresRootsAndElicitation()
    {
        JsonElement p = McpJsonRpc.BuildInitializeParams();
        JsonElement caps = p.GetProperty("capabilities");

        await Assert.That(p.GetProperty("protocolVersion").GetString()).IsEqualTo("2024-11-05");
        await Assert.That(caps.GetProperty("roots").GetProperty("listChanged").GetBoolean()).IsTrue();
        await Assert.That(caps.GetProperty("elicitation").ValueKind).IsEqualTo(JsonValueKind.Object);
        await Assert.That(p.GetProperty("clientInfo").GetProperty("name").GetString()).IsEqualTo("harbor");
    }

    [Test]
    public async Task InitializedNotification_HasMethodButNoId()
    {
        JsonElement n = McpJsonRpc.BuildNotification("notifications/initialized");

        await Assert.That(n.GetProperty("jsonrpc").GetString()).IsEqualTo("2.0");
        await Assert.That(n.GetProperty("method").GetString()).IsEqualTo("notifications/initialized");
        await Assert.That(n.TryGetProperty("id", out _)).IsFalse();
    }

    [Test]
    public async Task RootsListResult_UsesFileUri()
    {
        JsonElement r = McpJsonRpc.BuildRootsListResult(Path.GetTempPath());
        string uri = r.GetProperty("roots")[0].GetProperty("uri").GetString()!;

        await Assert.That(uri).StartsWith("file://");
    }
}
