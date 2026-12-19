using Harbor.Abstractions.Permissions;
namespace Harbor.Abstractions.Tests;
public class PermissionRulesetTests
{
    // #1770: the default-ruleset vectors used to be one copy-pasted method
    // each. The assert never changed — only the (tool, argPath, action) triple
    // did. Every row keeps its original test name as the case display name.
    [Test]
    [Arguments("read", "any-file.txt", PermissionAction.Allow, DisplayName = "Default_AllowsRead")]
    [Arguments("write", "/etc/passwd", PermissionAction.Ask, DisplayName = "Default_Asks_ForWrite_RootLevel")]
    [Arguments("edit", ".env", PermissionAction.Deny, DisplayName = "Default_Denies_EnvFiles")]
    [Arguments("bash", "rm -rf /", PermissionAction.Deny, DisplayName = "Default_Denies_RmRfRoot")]
    [Arguments("bash", "sudo rm file", PermissionAction.Deny, DisplayName = "Default_Denies_Sudo")]
    [Arguments("bash", "ls -la", PermissionAction.Allow, DisplayName = "Default_Allows_BashLs")]
    [Arguments("write", "src/Program.cs", PermissionAction.Allow, DisplayName = "Default_Allows_SrcWrite")]
    [Arguments("read", "src/main.cs", PermissionAction.Allow, DisplayName = "Default_Allows_ReadSrcMain")]
    [Arguments("bash", "cat README.md", PermissionAction.Allow, DisplayName = "Default_Allows_BashCat")]
    [Arguments("edit", "src/main.cs", PermissionAction.Allow, DisplayName = "Default_Allows_EditSrcMain")]
    [Arguments("edit", "*.env", PermissionAction.Deny, DisplayName = "Default_Denies_EnvGlob")]
    [Arguments("bash", "sudo ls", PermissionAction.Deny, DisplayName = "Default_Denies_SudoLs")]
    [Arguments("write", "src/main.cs", PermissionAction.Allow, DisplayName = "Default_Allows_SrcWriteMain")]
    public async Task Default_Evaluate_MatchesTheExpectedAction(string tool, string argPath, PermissionAction expected)
    {
        var action = PermissionRuleset.Default.Evaluate(tool, argPath);
        await Assert.That(action).IsEqualTo(expected);
    }

    // The Registries.Tests PermissionRulesetTests methods, unioned here
    // (V14-03): the drifted default vectors above are the security coverage,
    // and these methods keep their original names and assertions.
    [Test]
    public async Task PermissionRuleset_Empty_Evaluate_ReturnsAsk()
    {
        await Assert.That(PermissionRuleset.Empty.Evaluate("read", "any/path")).IsEqualTo(PermissionAction.Ask);
    }

    [Test]
    public async Task PermissionRuleset_CustomAllowAll_Evaluate_ReturnsAllow()
    {
        var ruleset = new PermissionRuleset(new[]
        {
            new PermissionRule("*", "*", PermissionAction.Allow)
        });
        // NOTE: destructive bash (rm -rf /) is unconditionally denied by the
        // A2 guard regardless of Allow rules — assert on a benign command.
        await Assert.That(ruleset.Evaluate("bash", "ls -la")).IsEqualTo(PermissionAction.Allow);
    }

    [Test]
    public async Task PermissionRuleset_DenyBash_Evaluate_ReturnsDeny()
    {
        var ruleset = new PermissionRuleset(new[]
        {
            new PermissionRule("bash", "*", PermissionAction.Deny)
        });
        await Assert.That(ruleset.Evaluate("bash", "ls")).IsEqualTo(PermissionAction.Deny);
    }

    [Test]
    public async Task PermissionRuleset_PathSpecificRule_Evaluate_ReturnsCorrectAction()
    {
        var ruleset = new PermissionRuleset(new[]
        {
            new PermissionRule("read", "src/*", PermissionAction.Allow),
            new PermissionRule("read", "*", PermissionAction.Deny)
        });
        await Assert.That(ruleset.Evaluate("read", "src/main.cs")).IsEqualTo(PermissionAction.Allow);
        await Assert.That(ruleset.Evaluate("read", "secret.txt")).IsEqualTo(PermissionAction.Deny);
    }

    [Test]
    public async Task PermissionRuleset_Merge_CombinesRulesets()
    {
        var baseRuleset = new PermissionRuleset(new[]
        {
            new PermissionRule("read", "*", PermissionAction.Allow)
        });
        var overrideRuleset = new PermissionRuleset(new[]
        {
            new PermissionRule("read", "*.secret", PermissionAction.Deny)
        });
        var merged = baseRuleset.Merge(overrideRuleset);
        await Assert.That(merged.Evaluate("read", "*.secret")).IsEqualTo(PermissionAction.Deny);
        await Assert.That(merged.Evaluate("read", "normal.txt")).IsEqualTo(PermissionAction.Allow);
    }

    [Test]
    public async Task PermissionRuleset_Default_ReadAllowed()
    {
        await Assert.That(PermissionRuleset.Default.Evaluate("read", "src/main.cs")).IsEqualTo(PermissionAction.Allow);
    }

    [Test]
    public async Task PermissionRuleset_Default_TreeAllowed()
    {
        await Assert.That(PermissionRuleset.Default.Evaluate("tree", "src")).IsEqualTo(PermissionAction.Allow);
    }

    [Test]
    public async Task Merge_UserRulesOverride()
    {
        var userRules = new PermissionRuleset(new[]
        {
            new PermissionRule("write", "*", PermissionAction.Allow)
        });

        var merged = PermissionRuleset.Default.Merge(userRules);
        // Relative workspace path: user Allow override applies.
        var relative = merged.Evaluate("write", "src/Program.cs");
        await Assert.That(relative).IsEqualTo(PermissionAction.Allow);

        // A1 (security hardening): rooted paths have no workspace-relative meaning,
        // so glob Allow rules are skipped and the decision falls through to Ask.
        var absolute = merged.Evaluate("write", "/etc/passwd");
        await Assert.That(absolute).IsEqualTo(PermissionAction.Ask);
    }

    [Test]
    public async Task Evaluate_UnmatchedPermission_ReturnsAsk()
    {
        var ruleset = new PermissionRuleset(Array.Empty<PermissionRule>());
        var action = ruleset.Evaluate("custom_tool", "*");
        await Assert.That(action).IsEqualTo(PermissionAction.Ask);
    }

    [Test]
    public async Task Default_And_Empty_Are_Cached_Singletons()
    {
        await Assert.That(ReferenceEquals(PermissionRuleset.Default, PermissionRuleset.Default)).IsTrue();
        await Assert.That(ReferenceEquals(PermissionRuleset.Empty, PermissionRuleset.Empty)).IsTrue();
    }

    [Test]
    public async Task Identical_Rulesets_Are_Equal_With_Same_Hash()
    {
        var a = new PermissionRuleset(new[] { new PermissionRule("read", "*", PermissionAction.Allow) });
        var b = new PermissionRuleset(new[] { new PermissionRule("read", "*", PermissionAction.Allow) });
        await Assert.That(a.Equals(b)).IsTrue();
        await Assert.That(b.Equals(a)).IsTrue();
        await Assert.That(a == b).IsTrue();
        await Assert.That(a.GetHashCode()).IsEqualTo(b.GetHashCode());
    }

    [Test]
    public async Task Rule_Order_Does_Not_Affect_Equality()
    {
        var a = new PermissionRuleset(new[]
        {
            new PermissionRule("read", "*", PermissionAction.Allow),
            new PermissionRule("edit", "*.env", PermissionAction.Deny)
        });
        var b = new PermissionRuleset(new[]
        {
            new PermissionRule("edit", "*.env", PermissionAction.Deny),
            new PermissionRule("read", "*", PermissionAction.Allow)
        });
        await Assert.That(a.Equals(b)).IsTrue();
        await Assert.That(a.GetHashCode()).IsEqualTo(b.GetHashCode());
    }

    [Test]
    public async Task Different_Rules_Are_Not_Equal()
    {
        var a = new PermissionRuleset(new[] { new PermissionRule("read", "*", PermissionAction.Allow) });
        var b = new PermissionRuleset(new[] { new PermissionRule("read", "*", PermissionAction.Ask) });
        await Assert.That(a.Equals(b)).IsFalse();
        await Assert.That(a == b).IsFalse();
    }

    [Test]
    public async Task Injected_Policy_Guards_New_Tool_Without_Contract_Edit()
    {
        var ruleset = new PermissionRuleset(
            new[] { new PermissionRule("mytool", "*", PermissionAction.Allow) },
            new IArgSafetyPolicy[] { new DenyMyToolPolicy() });
        await Assert.That(ruleset.Evaluate("mytool", "anything")).IsEqualTo(PermissionAction.Deny);
    }

    [Test]
    public async Task Custom_PathGuard_Set_Suppresses_Traversal_Allow()
    {
        var ruleset = new PermissionRuleset(
            new[] { new PermissionRule("mytool", "src/*", PermissionAction.Allow) },
            new IArgSafetyPolicy[] { new PathGuardSafetyPolicy(new[] { "mytool" }) });
        await Assert.That(ruleset.Evaluate("mytool", "src/../../etc/passwd")).IsEqualTo(PermissionAction.Ask);
        await Assert.That(ruleset.Evaluate("mytool", "src/Program.cs")).IsEqualTo(PermissionAction.Allow);
    }

    [Test]
    public async Task MatchesPattern_BackslashInArgPath_MatchesSlashPattern()
    {
        var rule = new PermissionRule("read", "src/*", PermissionAction.Allow);
        await Assert.That(rule.MatchesPattern("src\\a.cs")).IsTrue();
    }

    [Test]
    public async Task MatchesPattern_BackslashInPattern_MatchesSlashArg()
    {
        var rule = new PermissionRule("read", "src\\*", PermissionAction.Allow);
        await Assert.That(rule.MatchesPattern("src/a.cs")).IsTrue();
    }

    [Test]
    public async Task MatchesPattern_MixedSeparators_Match()
    {
        var rule = new PermissionRule("read", "src\\sub/*", PermissionAction.Allow);
        await Assert.That(rule.MatchesPattern("src/sub\\a.cs")).IsTrue();
        await Assert.That(rule.MatchesPattern("src\\sub/a.cs")).IsTrue();
    }

    [Test]
    public async Task MatchesPattern_SeparatorClass_DoesNotOverMatch()
    {
        var rule = new PermissionRule("read", "src/*.cs", PermissionAction.Allow);
        await Assert.That(rule.MatchesPattern("src/a.cs")).IsTrue();
        await Assert.That(rule.MatchesPattern("srcx/a.cs")).IsFalse();
        await Assert.That(rule.MatchesPattern("other/a.cs")).IsFalse();
    }

    [Test]
    public async Task Evaluate_Dispatches_AppliesTo_Once_Per_Policy()
    {
        var counting = new CountingPolicy("mytool");
        var ruleset = new PermissionRuleset(
            new[]
            {
                new PermissionRule("mytool", "one", PermissionAction.Allow),
                new PermissionRule("mytool", "two", PermissionAction.Allow),
                new PermissionRule("mytool", "three", PermissionAction.Allow)
            },
            new IArgSafetyPolicy[] { counting });

        var action = ruleset.Evaluate("mytool", "none");

        // Three Allow rules miss their patterns, so the old SuppressAllow called
        // AppliesTo once per rule on top of the first pass (four calls total).
        await Assert.That(action).IsEqualTo(PermissionAction.Ask);
        await Assert.That(counting.AppliesToCalls).IsEqualTo(1);
    }

    private sealed class CountingPolicy : IArgSafetyPolicy
    {
        private readonly string _permission;

        public CountingPolicy(string permission) => _permission = permission;

        public int AppliesToCalls { get; private set; }

        public bool AppliesTo(string permission)
        {
            AppliesToCalls++;
            return string.Equals(permission, _permission, StringComparison.OrdinalIgnoreCase);
        }

        public PermissionAction? PreEvaluate(string argPath) => null;

        public IReadOnlyList<string>? GetExtraDenyTargets(string argPath) => null;

        public bool SuppressAllow(string rulePattern, string argPath) => false;
    }

    private sealed class DenyMyToolPolicy : IArgSafetyPolicy
    {
        public bool AppliesTo(string permission) =>
            permission.Equals("mytool", StringComparison.OrdinalIgnoreCase);

        public PermissionAction? PreEvaluate(string argPath) => PermissionAction.Deny;

        public IReadOnlyList<string>? GetExtraDenyTargets(string argPath) => null;

        public bool SuppressAllow(string rulePattern, string argPath) => false;
    }
}
