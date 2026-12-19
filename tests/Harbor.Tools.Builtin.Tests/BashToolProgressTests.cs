using System.Text.Json;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Tools;
using Harbor.TestKit;
using Microsoft.Extensions.Logging.Abstractions;

namespace Harbor.Tools.Builtin.Tests;

/// <summary>
///     #3182: BashTool reports throttled progress through the public
///     ToolContext.ReportProgress callback so a long-running shell command is
///     visible to the host.
/// </summary>
public class BashToolProgressTests
{
    [Test]
    public async Task Bash_ReportsRunningProgress_ThroughToolContextCallback()
    {
        var updates = new List<ToolProgressUpdate>();
        object gate = new();
        FakeProcessProxy proxy = new()
        {
            Build = _ => new FakeProcessHandle(["working..."], [], 0)
        };
        var tool = new BashTool(proxy, NullLogger<BashTool>.Instance);
        var args = JsonDocument.Parse("""{"command":"echo hi","timeout":5}""").RootElement;
        ToolContext context = TestToolContext.Create(reportProgress: (update, _) =>
        {
            lock (gate) updates.Add(update);
            return Task.CompletedTask;
        });

        ToolResult result = await tool.ExecuteAsync(args, context).WaitAsync(TimeSpan.FromSeconds(15));

        await Assert.That(result.IsError).IsFalse();
        int count;
        string? firstStatus;
        lock (gate)
        {
            count = updates.Count;
            firstStatus = updates.Count > 0 ? updates[0].Status : null;
        }

        await Assert.That(count).IsGreaterThan(0);
        await Assert.That(firstStatus ?? string.Empty).Contains("Running");
    }
}
