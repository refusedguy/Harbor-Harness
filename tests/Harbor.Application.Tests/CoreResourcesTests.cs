using System.Reflection;
using TUnit.Assertions;

namespace Harbor.Application.Tests;

public class CoreResourcesTests
{
    // #1615: anchor by an Application assembly type picked for stability —
    // the retry CONTRACTS are the vocabulary Harbor.Application owns for the
    // rest of the plan-A split.
    private static readonly Type CoreResourcesType = typeof(Harbor.Application.Resilience.IRetryPolicy).Assembly.GetType("Harbor.Application.Resources.CoreResources")!;
    private static readonly MethodInfo GetErrorMethod = CoreResourcesType.GetMethod("GetError", BindingFlags.Public | BindingFlags.Static)!;

    private static string GetError(string name) => (string)GetErrorMethod.Invoke(null, new object[] { name })!;

    [Test]
    public async Task GetError_AgentFailed_ReturnsTemplate()
    {
        await Assert.That(GetError("AgentFailed")).IsEqualTo("Agent failed: {0}");
    }

    [Test]
    public async Task GetError_ReturnsKey_ForUnknownKey()
    {
        await Assert.That(GetError("NonExistentError456")).IsEqualTo("NonExistentError456");
    }
}
