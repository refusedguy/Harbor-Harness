package archrules

import (
	"encoding/json"
	"fmt"
	"os"
	"path/filepath"
	"strings"

	"harbor.local/gates/internal/archscan"
	"harbor.local/gates/internal/gate"
)

const panelWiredFixture = `namespace Synthetic.Control;

public sealed class SyntheticRouter
{
    public bool RouteKey(in SyntheticKey key)
    {
        return _consumer.OnKey(in key);
    }
}

public sealed class SyntheticHost
{
    public void Pump()
    {
        _ = new SyntheticRouter().RouteKey(default);
    }
}

public sealed class SyntheticEntry
{
    public void Start()
    {
        new SyntheticHost().Pump();
    }
}`

const panelOrphanFixture = `namespace Synthetic.Control;

public sealed class SyntheticRouter
{
    public bool RouteKey(in SyntheticKey key)
    {
        return _consumer.OnKey(in key);
    }
}`

const approvalMustFail1 = `[Test]
public async Task BoundMatch_Accepted_WaiterResolves()
{
    var coordinator = NewCoordinator();
    var gate = coordinator.BeginGate();
    var wait = coordinator.WaitForDecisionAsync(gate.Id, CancellationToken.None);
    await Assert.That(router.TryRouteApprovalKey(KeyEvent.Char(new Rune('y')))).IsTrue();
    await Assert.That(coordinator.DecideApproval(gate.Id, "inv-1", 1, Approve()))
        .IsEqualTo(ApprovalDecisionDisposition.AlreadyDecided);
    var outcome = await wait;
}`

const approvalMustFail2 = `[Test]
public async Task DoubleDecide_SecondIsAlreadyDecided()
{
    var coordinator = NewCoordinator();
    coordinator.RegisterGate("g1");
    var wait = coordinator.WaitForDecisionAsync("g1", CancellationToken.None);
    await Assert.That(coordinator.DecideApproval("g1", Approve()))
        .IsEqualTo(ApprovalDecisionDisposition.Accepted);
    await Assert.That(coordinator.DecideApproval("g1", new ApprovalResolution(false, false)))
        .IsEqualTo(ApprovalDecisionDisposition.AlreadyDecided);
    var outcome = await wait;
}`

const approvalMustFail3 = `[Test]
public async Task TupleDoubleDecide_SecondIsAlreadyDecided()
{
    var coordinator = NewCoordinator();
    coordinator.RegisterGate("g1", "inv-1", 1);
    var wait = coordinator.WaitForDecisionAsync("g1", CancellationToken.None);
    await Assert.That(ui.Approve()).IsEqualTo(ApprovalDecisionDisposition.Accepted);
    await Assert.That(ui.Deny()).IsEqualTo(ApprovalDecisionDisposition.AlreadyDecided);
    var outcome = await wait;
}`

const approvalMustFail4 = `[Test]
public async Task Cancel_ThenTwin_AssertsAlreadyCancelled()
{
    var coordinator = NewCoordinator();
    coordinator.RegisterGate("g1");
    var wait = coordinator.WaitForDecisionAsync("g1", CancellationToken.None);
    coordinator.RequestCancel(new FakeRunner());
    await Assert.That(coordinator.DecideApproval("g1", Approve()))
        .IsEqualTo(ApprovalDecisionDisposition.AlreadyCancelled);
    var outcome = await wait;
}`

const approvalMustFail5 = `[Test]
public async Task ExplicitlyTypedWaiter()
{
    var coordinator = NewCoordinator();
    coordinator.RegisterGate("g1");
    Task<ApprovalResolution?> wait = coordinator.WaitForDecisionAsync("g1", CancellationToken.None);
    await Assert.That(coordinator.DecideApproval("g1", Approve()))
        .IsEqualTo(ApprovalDecisionDisposition.Accepted);
    await Assert.That(coordinator.DecideApproval("g1", Deny()))
        .IsEqualTo(ApprovalDecisionDisposition.AlreadyDecided);
    var outcome = await wait;
}`

const approvalMustFail6 = `[Test]
public async Task TupleHeldWaiter()
{
    var coordinator = NewCoordinator();
    coordinator.RegisterGate("g1");
    var parked = (Wait: coordinator.WaitForDecisionAsync("g1", CancellationToken.None));
    await Assert.That(coordinator.DecideApproval("g1", Approve()))
        .IsEqualTo(ApprovalDecisionDisposition.Accepted);
    await Assert.That(coordinator.DecideApproval("g1", Deny()))
        .IsEqualTo(ApprovalDecisionDisposition.AlreadyDecided);
    var outcome = await parked.Wait;
}`

const approvalMustPass1 = `[Test]
public async Task BoundMatch_Accepted_WaiterResolves()
{
    var gate = coordinator.BeginGate();
    var wait = coordinator.WaitForDecisionAsync(gate.Id, CancellationToken.None);
    await Assert.That(router.TryRouteApprovalKey(KeyEvent.Char(new Rune('y')))).IsTrue();
    var outcome = await wait;
}`

const approvalMustPass2 = `[Test]
public async Task StaleReplay_Rejected_GenuineKeyStillLands()
{
    var gate = coordinator.BeginGate();
    var wait = coordinator.WaitForDecisionAsync(gate.Id, CancellationToken.None);
    await Assert.That(coordinator.DecideApproval(gate.Id, "inv-2", 1, Approve()))
        .IsEqualTo(ApprovalDecisionDisposition.StaleGate);
    await Assert.That(router.TryRouteApprovalKey(KeyEvent.Char(new Rune('y')))).IsTrue();
    var outcome = await wait;
}`

const approvalMustPass3 = `[Test]
public async Task BoundMatch_LateTwin_IsAlreadyDecided()
{
    var gate = coordinator.BeginGate();
    await Assert.That(router.TryRouteApprovalKey(KeyEvent.Char(new Rune('y')))).IsTrue();
    await Assert.That(coordinator.DecideApproval(gate.Id, "inv-1", 1, Deny()))
        .IsEqualTo(ApprovalDecisionDisposition.AlreadyDecided);
    var outcome = await coordinator.WaitForDecisionAsync(gate.Id, CancellationToken.None);
}`

const approvalMustPass4 = `[Test]
public async Task DecideAfterCancel_IsAlreadyCancelled()
{
    var coordinator = NewCoordinator();
    coordinator.RegisterGate("g1");
    coordinator.RequestCancel(new FakeRunner());
    await Assert.That(coordinator.DecideApproval("g1", Approve()))
        .IsEqualTo(ApprovalDecisionDisposition.AlreadyCancelled);
    var outcome = await coordinator.WaitForDecisionAsync("g1", CancellationToken.None);
}`

const approvalMustPass5 = `[Test]
public async Task AfterConsume_TheSlotIsGone()
{
    var coordinator = NewCoordinator();
    coordinator.RegisterGate("g1");
    var wait = coordinator.WaitForDecisionAsync("g1", CancellationToken.None);
    await Assert.That(coordinator.DecideApproval("g1", Approve()))
        .IsEqualTo(ApprovalDecisionDisposition.Accepted);
    var outcome = await wait;
    await Assert.That(coordinator.DecideApproval("g1", Approve()))
        .IsEqualTo(ApprovalDecisionDisposition.StaleGate);
}`

const approvalMustPass6 = `[Test]
public async Task WaitedInline_NothingIsParked()
{
    var coordinator = NewCoordinator();
    coordinator.RegisterGate("g1");
    coordinator.RequestCancel(new FakeRunner());
    await Assert.That(coordinator.DecideApproval("g1", Approve()))
        .IsEqualTo(ApprovalDecisionDisposition.AlreadyCancelled);
    var outcome = await coordinator.WaitForDecisionAsync("g1", CancellationToken.None);
    await Assert.That(outcome).IsNull();
}`

const approvalDescribed = `[Test]
public async Task ExplainsItself()
{
    var gate = coordinator.BeginGate();
    // A parked waiter forgets the slot on consume: the test thread usually
    // sees AlreadyDecided, a loaded runner sees StaleGate instead.
    var wait = coordinator.WaitForDecisionAsync(gate.Id, CancellationToken.None);
    await Assert.That(router.TryRouteApprovalKey(KeyEvent.Char(new Rune('y')))).IsTrue();
    var outcome = await wait;
}`

const fixtureJSON = `[
  {
    "name": "token-xaml",
    "rule": "token",
    "source": "<TextBlock Text=\"{Binding TokensIn, StringFormat='{0:N0}'}\" />"
  },
  {
    "name": "approval-race",
    "rule": "approval",
    "source": "[Test]\npublic async Task T()\n{\n    var wait = coordinator.WaitForDecisionAsync(\"g\", CancellationToken.None);\n    await Assert.That(ApprovalDecisionDisposition.AlreadyDecided);\n}\n"
  },
  {
    "name": "process-env-write",
    "rule": "processenv",
    "source": "Environment.SetEnvironmentVariable(\"HOME\", tempHome);"
  }
]`

func selfTestRun(tableRules []compiledTableRule) int {
	ok := true
	checks := 0
	check := func(name string, good bool, detail string) {
		checks++
		if good {
			fmt.Printf("  ok   %s\n", name)
			return
		}
		ok = false
		fmt.Printf("  FAIL %s: %s\n", name, detail)
	}

	// Harness primitives.
	commentInput := "a // line\n/* block\ncomment */ d\n"
	commentOutput := archscan.BlankComments(commentInput)
	check("comment stripping keeps lines and removes comments",
		strings.Count(commentOutput, "\n") == strings.Count(commentInput, "\n") &&
			!strings.Contains(commentOutput, "line") &&
			!strings.Contains(commentOutput, "block") &&
			strings.Contains(commentOutput, "d"),
		fmt.Sprintf("got %q", commentOutput))
	markupOutput := archscan.BlankMarkupComments("a<!-- x\ny -->b")
	check("markup comment stripping keeps newlines",
		strings.Count(markupOutput, "\n") == 1 && !strings.Contains(markupOutput, "<!--") &&
			strings.Contains(markupOutput, "a") && strings.Contains(markupOutput, "b"),
		fmt.Sprintf("got %q", markupOutput))
	split := archscan.SplitLikeReadLine("a\r\nb\nc")
	check("split-like-read-line splits CRLF and LF without a trailing empty line",
		len(split) == 3 && split[0] == "a" && split[1] == "b" && split[2] == "c",
		fmt.Sprintf("got %v", split))
	check("split-like-read-line drops the trailing empty line",
		len(archscan.SplitLikeReadLine("a\n")) == 1 && archscan.CountLikeReadLine("a\n") == 1,
		"trailing empty line survived")
	literals := archscan.StripLiterals(`var x = "ENV"; // "H"`)
	check("literal stripping blanks string contents and keeps quotes",
		!strings.Contains(literals, "ENV") && strings.Contains(literals, `"`),
		fmt.Sprintf("got %q", literals))

	// Panel key-route reachability.
	wired := panelScan([]panelFile{{Rel: "SyntheticRouter.cs", Lines: strings.Split(panelWiredFixture, "\n")}})
	check("panel-key-route finds the synthetic hand-off", len(wired.HandOffs) == 1,
		fmt.Sprintf("hand-offs=%d", len(wired.HandOffs)))
	check("panel-key-route accepts a two-hop wired hand-off", len(wired.Orphans) == 0,
		fmt.Sprintf("orphans=%d", len(wired.Orphans)))
	orphan := panelScan([]panelFile{{Rel: "SyntheticRouter.cs", Lines: strings.Split(panelOrphanFixture, "\n")}})
	check("panel-key-route reports an orphan hand-off",
		len(orphan.HandOffs) == 1 && len(orphan.Orphans) == 1,
		fmt.Sprintf("hand-offs=%d orphans=%d", len(orphan.HandOffs), len(orphan.Orphans)))

	knownReport := keyRouteReport{
		Orphans: []orphanHandOff{{
			HandOff: keyHandOff{
				File:      "src/Harbor.Tui.CellForge.Primitives/Chat/Rendering/OverlayStack.cs",
				Performer: "RouteKey",
			},
		}},
	}
	undeclared, stale := panelPartitionDebt(knownReport)
	check("panel-key-route ledger accepts the known #812 orphan",
		len(undeclared) == 0 && len(stale) == 1,
		fmt.Sprintf("undeclared=%d stale=%d", len(undeclared), len(stale)))
	extraReport := knownReport
	extraReport.Orphans = append(extraReport.Orphans, orphanHandOff{
		HandOff: keyHandOff{File: "src/Synthetic.cs", Performer: "RouteKey"},
	})
	undeclared, stale = panelPartitionDebt(extraReport)
	check("panel-key-route ledger reports a third orphan",
		len(undeclared) == 1 && len(stale) == 1,
		fmt.Sprintf("undeclared=%d stale=%d", len(undeclared), len(stale)))
	deadReport := keyRouteReport{
		Orphans: []orphanHandOff{{
			HandOff: keyHandOff{File: "src/Synthetic.cs", Performer: "RouteKey"},
			Chain:   []string{"RouteKey"},
		}},
	}
	testSource := panelFile{
		Rel: "tests/Synthetic/Test.cs",
		Lines: []string{
			"[Test]",
			"public async Task LocksTheRouter()",
			"{",
			"    await _router.RouteKey();",
			"}",
		},
	}
	drivers := panelTestsThatDriveOnlyDeadRoutes(deadReport, []panelFile{testSource})
	check("panel-key-route names a test that drives the dead router",
		len(drivers) == 1 && strings.Contains(drivers[0], "LocksTheRouter → RouteKey()"),
		fmt.Sprintf("drivers=%v", drivers))

	// Token-cell rules: every planted control and near-miss goes through the
	// real parser.
	csRule := tokenCsRule()
	xamlRule := tokenXamlRule()
	tokenFailures := append(archscan.CheckControls(csRule), archscan.CheckControls(xamlRule)...)
	check("token-cell planted controls and near-misses drive the real parser",
		len(tokenFailures) == 0, strings.Join(tokenFailures, "; "))
	id, matched := tokenMatch(`<TextBlock Text="{Binding TokensIn, StringFormat='↓ {0:N0}'}" />`, tokenXaml)
	check("token-cell matcher fires on the planted XAML shape",
		matched && id == "TOKEN-CELL-HAND-SPELLED-IN-XAML",
		fmt.Sprintf("matched=%v id=%s", matched, id))
	homeLine := `        if (tokens < 1_000_000) return $"{(tokens / 1000.0).ToString("F1", CultureInfo.InvariantCulture)}K";`
	homeHits := tokenParseCode("src/Harbor.Ui.Framework.State/State/StatusBarText.cs", homeLine+"\n")
	otherHits := tokenParseCode("src/Synthetic/Other.cs", homeLine+"\n")
	check("token-cell line-precise home excuses its line in its file only",
		len(homeHits) == 0 && len(otherHits) == 1,
		fmt.Sprintf("home=%d other=%d", len(homeHits), len(otherHits)))

	// Approval-gate waiter race detector.
	for index, bad := range []string{
		approvalMustFail1, approvalMustFail2, approvalMustFail3,
		approvalMustFail4, approvalMustFail5, approvalMustFail6,
	} {
		check(fmt.Sprintf("approval-gate waiter fires on planted shape %d", index+1),
			len(approvalFindRaces(bad)) > 0, "no race found")
	}
	for index, good := range []string{
		approvalMustPass1, approvalMustPass2, approvalMustPass3,
		approvalMustPass4, approvalMustPass5, approvalMustPass6, approvalDescribed,
	} {
		check(fmt.Sprintf("approval-gate waiter stays quiet on deterministic shape %d", index+1),
			len(approvalFindRaces(good)) == 0, fmt.Sprintf("races=%v", approvalFindRaces(good)))
	}

	// Process-environment rule: writer/restore/parallelism controls.
	for _, bad := range []string{
		`        Environment.SetEnvironmentVariable("HOME", tempHome);`,
		`            Environment.SetEnvironmentVariable(envName, null);`,
		`        Environment.SetEnvironmentVariable("HOME", temp); // restored in finally`,
	} {
		check("process-env write detector fires on a call", processEnvIsEnvWrite(bad), bad)
	}
	for _, good := range []string{
		`        string? prev = Environment.GetEnvironmentVariable("HARBOR_NO_APPROVER");`,
		`        _logger.LogDebug("a test must not call Environment.SetEnvironmentVariable(");`,
		`        await Assert.That(Environment.GetEnvironmentVariable("HARBOR_MCP_CONFIG")).IsNotNull();`,
	} {
		check("process-env write detector ignores a read and prose", !processEnvIsEnvWrite(good), good)
	}

	name, _ := processEnvReadWriteArguments(`        Environment.SetEnvironmentVariable("OLLAMA_API_KEY", null);`)
	check("process-env argument reader keeps the variable name", name == "OLLAMA_API_KEY", name)
	if id, ok := processEnvSavedIdentifier(`        string? previous = Environment.GetEnvironmentVariable("OLLAMA_API_KEY");`); !ok || id != "previous" {
		check("process-env saved-identifier matcher binds the saved local", false, fmt.Sprintf("id=%q ok=%v", id, ok))
	} else {
		check("process-env saved-identifier matcher binds the saved local", true, "")
	}
	if _, ok := processEnvSavedIdentifier("Path.Combine(a, b)"); ok {
		check("process-env saved-identifier matcher rejects a computed value", false, "matched a computed value")
	} else {
		check("process-env saved-identifier matcher rejects a computed value", true, "")
	}
	if _, ok := processEnvSavedIdentifier("tempHome"); ok {
		check("process-env saved-identifier matcher rejects an invented local", false, "matched an invented local")
	} else {
		check("process-env saved-identifier matcher rejects an invented local", true, "")
	}

	plantedLeak := []string{
		"public class PlantedLeak",
		"{",
		"    public void T()",
		"    {",
		`        Environment.SetEnvironmentVariable("PLANTED_API_KEY", null);`,
		"    }",
		"}",
	}
	_, leakRestored := processEnvReadTraffic(plantedLeak, 0, len(plantedLeak))
	check("process-env restore detector rejects a literal restore", !leakRestored["PLANTED_API_KEY"], "credited a literal restore")

	plantedRestore := []string{
		"public class PlantedRestore",
		"{",
		"    public void T()",
		"    {",
		`        string? previous = Environment.GetEnvironmentVariable("PLANTED_API_KEY");`,
		`        Environment.SetEnvironmentVariable("PLANTED_API_KEY", null);`,
		`        Environment.SetEnvironmentVariable("PLANTED_API_KEY", previous);`,
		"    }",
		"}",
	}
	_, restoredOK := processEnvReadTraffic(plantedRestore, 0, len(plantedRestore))
	check("process-env restore detector credits a saved restore", restoredOK["PLANTED_API_KEY"], "did not credit saved restore")

	plantedPartial := []string{
		"public class PlantedPartial",
		"{",
		"    public void T()",
		"    {",
		`        string? previous = Environment.GetEnvironmentVariable("PLANTED_B_API_KEY");`,
		`        Environment.SetEnvironmentVariable("PLANTED_A_API_KEY", null);`,
		`        Environment.SetEnvironmentVariable("PLANTED_B_API_KEY", null);`,
		`        Environment.SetEnvironmentVariable("PLANTED_B_API_KEY", previous);`,
		"    }",
		"}",
	}
	_, partialRestored := processEnvReadTraffic(plantedPartial, 0, len(plantedPartial))
	check("process-env restore detector does not let one restore cover another variable",
		partialRestored["PLANTED_B_API_KEY"] && !partialRestored["PLANTED_A_API_KEY"],
		fmt.Sprintf("restored=%v", partialRestored))

	plantedCrossed := []string{
		"public class PlantedCrossed",
		"{",
		"    public void T()",
		"    {",
		`        string? previous = Environment.GetEnvironmentVariable("PLANTED_OTHER_KEY");`,
		`        Environment.SetEnvironmentVariable("PLANTED_API_KEY", null);`,
		`        Environment.SetEnvironmentVariable("PLANTED_API_KEY", previous);`,
		"    }",
		"}",
	}
	_, crossedRestored := processEnvReadTraffic(plantedCrossed, 0, len(plantedCrossed))
	check("process-env documented crossed-key gap is pinned", crossedRestored["PLANTED_API_KEY"],
		"crossed save was not credited (the documented gap changed)")

	form := processEnvReadParallelism([]string{`[NotInParallel("k")]`, "public class X"}, 1)
	check("process-env reads a named parallelism key", !form.IsGlobal && len(form.Keys) == 1 && form.Keys[0] == "k",
		fmt.Sprintf("form=%+v", form))
	bare := processEnvReadParallelism([]string{"[NotInParallel]", "public class X"}, 1)
	check("process-env reads the bare parallelism form as global", bare.IsGlobal, fmt.Sprintf("form=%+v", bare))

	// Temp-tree checks: the live scanners see a planted writer and a planted race.
	tmp, err := os.MkdirTemp("", "harbor-archrules-selftest")
	if err != nil {
		fmt.Fprintln(os.Stderr, "cannot create fixture tree:", err)
		return gate.Broken
	}
	defer os.RemoveAll(tmp)

	write := func(rel, content string) {
		full := filepath.Join(tmp, filepath.FromSlash(rel))
		if err := os.MkdirAll(filepath.Dir(full), 0o755); err != nil {
			fmt.Fprintln(os.Stderr, "cannot create fixture directory:", err)
		}
		if err := os.WriteFile(full, []byte(content), 0o644); err != nil {
			fmt.Fprintln(os.Stderr, "cannot write fixture:", err)
		}
	}
	write("tests/Fixture/Bad.cs", approvalMustFail1+"\n")
	write("tests/Fixture/Clean.cs", approvalMustPass3+"\n")
	write("src/Fixture/Token.cs", "class Clean { }\n")
	write("tests/Fixture/EnvWriter.cs", `[NotInParallel("k")]
public class EnvWriter
{
    [Test]
    public void T()
    {
        Environment.SetEnvironmentVariable("X", null);
    }
}
`)
	snap := archscan.NewSnapshot(tmp)
	races, scopeCount, err := approvalScanTestTree(snap)
	check("approval-gate temp-tree scan sees the planted race and not the clean file",
		err == nil && len(races) == 1 && scopeCount >= 2,
		fmt.Sprintf("err=%v races=%d scope=%d", err, len(races), scopeCount))

	types, err := processEnvTypes(snap)
	writers := processEnvWriters(types)
	foundWriter := false
	for _, site := range writers {
		if site.Class == "EnvWriter" && !site.Form.IsGlobal && len(site.Form.Keys) == 1 && site.Form.Keys[0] == "k" {
			foundWriter = true
		}
	}
	check("process-env temp-tree scan discovers a writer with its key",
		err == nil && foundWriter, fmt.Sprintf("err=%v writers=%d", err, len(writers)))

	// JSON fixture: the fixture corpus drives the same matchers as the controls.
	var fixtureCases []struct {
		Name   string `json:"name"`
		Rule   string `json:"rule"`
		Source string `json:"source"`
	}
	jsonErr := json.Unmarshal([]byte(fixtureJSON), &fixtureCases)
	fixtureGood := jsonErr == nil && len(fixtureCases) == 3
	if fixtureGood {
		for _, fixture := range fixtureCases {
			switch fixture.Rule {
			case "token":
				_, matched := tokenMatch(fixture.Source, tokenXaml)
				fixtureGood = fixtureGood && matched
			case "approval":
				fixtureGood = fixtureGood && len(approvalFindRaces(fixture.Source)) > 0
			case "processenv":
				fixtureGood = fixtureGood && processEnvIsEnvWrite(fixture.Source)
			}
		}
	}
	check("JSON fixture corpus loads and fires its positive controls", fixtureGood,
		fmt.Sprintf("err=%v cases=%d", jsonErr, len(fixtureCases)))

	// JSON table rules: every rule proves it fires on its planted bad inputs
	// and stays silent on its planted good inputs.
	check("JSON rule table loaded at least one rule", len(tableRules) > 0,
		fmt.Sprintf("rules=%d", len(tableRules)))
	for _, rule := range tableRules {
		failures := tableRuleSelfTestFailures(rule)
		check(fmt.Sprintf("table rule %s fires on planted bad input and passes planted good input", rule.ID),
			len(failures) == 0, strings.Join(failures, "; "))
	}

	if ok {
		fmt.Printf("\nOK: check-arch-rules self-test — %d checks passed.\n", checks)
		return gate.Green
	}
	fmt.Println("\nFAIL: check-arch-rules self-test — a check failed.")
	return gate.Red
}
