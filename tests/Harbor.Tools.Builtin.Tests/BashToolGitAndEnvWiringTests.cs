using System.Text.Json;
using Harbor.Abstractions.Models;
using Harbor.TestKit;
using Microsoft.Extensions.Logging.Abstractions;

namespace Harbor.Tools.Builtin.Tests;

/// <summary>
///     #3112: BashTool folds per-call env through ShellEnvironmentAggregator and
///     normalizes simple git branch/commit arguments through BranchNameGenerator
///     and ConventionalCommitMessage before the process seam is touched.
/// </summary>
public class BashToolGitAndEnvWiringTests
{
    private static (BashTool Tool, FakeProcessProxy Proxy) Tool()
    {
        FakeProcessProxy proxy = new()
        {
            Build = _ => new FakeProcessHandle(["done"], [], 0)
        };
        return (new BashTool(proxy, NullLogger<BashTool>.Instance), proxy);
    }

    [Test]
    public async Task InvalidEnvName_FailsBeforeProcessStarts()
    {
        (BashTool tool, FakeProcessProxy proxy) = Tool();
        var args = JsonDocument.Parse(
            """{"command":"echo hi","env":{"BAD-NAME":"x"}}""").RootElement;

        ToolResult result = await tool.ExecuteAsync(args, TestToolContext.Create())
            .WaitAsync(TimeSpan.FromSeconds(15));

        await Assert.That(result.IsError).IsTrue();
        await Assert.That(result.Output).Contains("invalid variable name");
        await Assert.That(proxy.LastSpec).IsNull();
    }

    [Test]
    public async Task ValidEnv_FlowsThroughAggregator_IntoProcessSpec()
    {
        (BashTool tool, FakeProcessProxy proxy) = Tool();
        var args = JsonDocument.Parse(
            """{"command":"echo hi","env":{"FOO":"bar"}}""").RootElement;

        ToolResult result = await tool.ExecuteAsync(args, TestToolContext.Create())
            .WaitAsync(TimeSpan.FromSeconds(15));

        await Assert.That(result.IsError).IsFalse();
        await Assert.That(proxy.LastSpec).IsNotNull();
        await Assert.That(proxy.LastSpec!.Environment!["FOO"]).IsEqualTo("bar");
    }

    [Test]
    public async Task GitBranch_DecoratedName_NormalizesBeforeLaunch()
    {
        (BashTool tool, FakeProcessProxy proxy) = Tool();
        var args = JsonDocument.Parse(
            """{"command":"git branch \"Add Login Flow\""}""").RootElement;

        ToolResult result = await tool.ExecuteAsync(args, TestToolContext.Create())
            .WaitAsync(TimeSpan.FromSeconds(15));

        await Assert.That(result.IsError).IsFalse();
        await Assert.That(proxy.LastSpec!.Arguments[^1]).IsEqualTo("git branch add-login-flow");
    }

    [Test]
    public async Task GitBranch_InvalidName_FailsBeforeProcessStarts()
    {
        (BashTool tool, FakeProcessProxy proxy) = Tool();
        var args = JsonDocument.Parse(
            """{"command":"git branch \"--- / ... ###\""}""").RootElement;

        ToolResult result = await tool.ExecuteAsync(args, TestToolContext.Create())
            .WaitAsync(TimeSpan.FromSeconds(15));

        await Assert.That(result.IsError).IsTrue();
        await Assert.That(result.Output).Contains("Invalid git branch name");
        await Assert.That(proxy.LastSpec).IsNull();
    }

    [Test]
    public async Task GitCommit_InvalidMessage_FailsBeforeProcessStarts()
    {
        (BashTool tool, FakeProcessProxy proxy) = Tool();
        var args = JsonDocument.Parse(
            """{"command":"git commit -m \"not conventional\""}""").RootElement;

        ToolResult result = await tool.ExecuteAsync(args, TestToolContext.Create())
            .WaitAsync(TimeSpan.FromSeconds(15));

        await Assert.That(result.IsError).IsTrue();
        await Assert.That(result.Output).Contains("Conventional Commits");
        await Assert.That(proxy.LastSpec).IsNull();
    }

    [Test]
    public async Task GitCommit_ConventionalMessage_LaunchesOnceWithCanonicalMessage()
    {
        (BashTool tool, FakeProcessProxy proxy) = Tool();
        var args = JsonDocument.Parse(
            """{"command":"git commit -m \"feat(auth): add login\""}""").RootElement;

        ToolResult result = await tool.ExecuteAsync(args, TestToolContext.Create())
            .WaitAsync(TimeSpan.FromSeconds(15));

        await Assert.That(result.IsError).IsFalse();
        string launched = proxy.LastSpec!.Arguments[^1];
        await Assert.That(launched).StartsWith("git commit -m ");
        await Assert.That(launched).Contains("feat(auth): add login");
    }
}
