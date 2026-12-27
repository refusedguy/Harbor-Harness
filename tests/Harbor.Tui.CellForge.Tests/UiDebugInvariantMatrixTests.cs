using CSharpFunctionalExtensions;
using Harbor.Tui.CellForge.UiDebug;
using TUnit.Assertions;
using TUnit.Core;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>
///     The automatic v0.7.0 UI invariant matrix over the headless ui-debug
///     snapshots: footer/sidebar parity, coordinate tab clicks, mascot state,
///     TableBlock rendering, system notices, overlay geometry and code copy.
/// </summary>
// Rendering reads process-wide theme/motion/mascot state; stay alone like UiDebugSnapshotTests.
[NotInParallel]
public sealed class UiDebugInvariantMatrixTests
{
    private static IReadOnlyList<UiDebugSnapshot> Run(UiDebugScenario scenario)
    {
        using var session = new UiDebugSession(scenario);
        Result<IReadOnlyList<UiDebugSnapshot>> result = session.Run();
        return result.IsSuccess
            ? result.Value
            : throw new InvalidOperationException(result.Error);
    }

    private static void Step(UiDebugSession session, UiDebugStep step)
    {
        var result = session.Apply(step);
        if (result.IsFailure)
        {
            throw new InvalidOperationException(result.Error);
        }
    }

    private static UiDebugSnapshot Frame(UiDebugSession session)
    {
        var result = session.Apply(new UiDebugStep("frame"));
        if (result.IsFailure)
        {
            throw new InvalidOperationException(result.Error);
        }

        Maybe<UiDebugSnapshot> maybe = result.Value;
        if (!maybe.HasValue)
        {
            throw new InvalidOperationException("frame step produced no snapshot");
        }

        return maybe.Value;
    }

    private static List<UiDebugNode> Flatten(UiDebugNode root)
    {
        var nodes = new List<UiDebugNode>();
        void Visit(UiDebugNode node)
        {
            nodes.Add(node);
            foreach (UiDebugNode child in node.Children)
            {
                Visit(child);
            }
        }

        Visit(root);
        return nodes;
    }

    private static bool Intersects(UiDebugRect a, UiDebugRect b) =>
        a.X < b.X + b.Width
        && a.X + a.Width > b.X
        && a.Y < b.Y + b.Height
        && a.Y + a.Height > b.Y;

    [Test]
    public async Task Invariant_FooterTokensCacheCostMatchSidebarAtEveryStep()
    {
        const string json = """
            {
              "name": "parity",
              "cols": 140,
              "rows": 40,
              "steps": [
                { "op": "history", "contextWindow": 10000, "messages": [
                  { "role": "user", "text": "hello", "id": "u1" },
                  { "role": "assistant", "text": "ok", "id": "a1" }
                ] },
                { "op": "frame" },
                { "op": "stepFinish", "inputTokens": 4300, "outputTokens": 100 },
                { "op": "frame" },
                { "op": "stats", "inputTokens": 12400, "outputTokens": 5200,
                  "costUsd": 0.0021, "cacheRead": 9300, "cacheWrite": 1200 },
                { "op": "frame" },
                { "op": "stats", "inputTokens": 15000, "outputTokens": 6000,
                  "costUsd": 0.0042, "cacheRead": 10000, "cacheWrite": 1500 },
                { "op": "frame" }
              ]
            }
            """;
        var parsed = UiDebugScenarioParser.Parse(json);
        await Assert.That(parsed.IsSuccess).IsTrue();
        IReadOnlyList<UiDebugSnapshot> frames = Run(parsed.Value);
        await Assert.That(frames.Count).IsEqualTo(4);

        foreach (UiDebugSnapshot snapshot in frames)
        {
            UiDebugSidebar sidebar = snapshot.Sidebar;
            await Assert.That((snapshot.Status.TokensIn ?? 0)).IsEqualTo(sidebar.TokensIn);
            await Assert.That((snapshot.Status.TokensOut ?? 0)).IsEqualTo(sidebar.TokensOut);
            await Assert.That((snapshot.Status.CachePercent ?? 0)).IsEqualTo(sidebar.CacheHitPercent);
            await Assert.That(Math.Abs((snapshot.Status.CostUsd ?? 0) - sidebar.CostUsd))
                .IsLessThan(1e-9);
            await Assert.That(snapshot.Sidebar.TokensCache).IsNotNull();
            UiDebugTokensCache tokens = snapshot.Sidebar.TokensCache!;
            await Assert.That(tokens.Present).IsTrue();
            await Assert.That(tokens.TokensLine).IsNotNull();
            await Assert.That(tokens.PromptTokens)
                .IsEqualTo(sidebar.TokensIn + sidebar.CacheRead + sidebar.CacheWrite);
            await Assert.That(tokens.CacheHitPercent).IsEqualTo(sidebar.CacheHitPercent);
            await Assert.That(Math.Abs(tokens.CostUsd - sidebar.CostUsd)).IsLessThan(1e-9);
        }

        string line = UiDebugSnapshotJson.Serialize(frames[2]);
        await Assert.That(line).Contains("\"tokensCache\"");
        await Assert.That(line).Contains("\"cachePercent\"");
    }

    [Test]
    public async Task Invariant_MouseClickOnSecondTabSwitchesAndCloseXCloses()
    {
        using var session = new UiDebugSession(new UiDebugScenario(
            Cols: 140,
            Rows: 40,
            Chrome: true,
            IncludeSidebar: true,
            IncludeTabStrip: true,
            Provider: "kilocode",
            Model: "test/model",
            Agent: "code"));
        Step(session, new UiDebugStep("openTab", SessionId: "s1", Title: "first", Active: true));
        Step(session, new UiDebugStep("openTab", SessionId: "s2", Title: "second", Active: false));
        UiDebugSnapshot before = Frame(session);
        await Assert.That(before.Tabs).IsNotNull();
        await Assert.That(before.Tabs!.ActiveTabId).IsEqualTo("s1");
        await Assert.That(before.Tabs.ActiveSessionId).IsEqualTo("s1");
        await Assert.That(before.Tabs.Items.Count).IsEqualTo(2);

        UiDebugNode secondTab = Flatten(before.Tree).Single(
            n => n.Path == "/panel/chat.tabs/tab/1" && n.Kind == "tab");
        UiDebugRect tabRect = secondTab.Rect;
        Step(session, new UiDebugStep(
            "mouse",
            Type: "click",
            X: tabRect.X + (tabRect.Width / 2),
            Y: tabRect.Y));
        UiDebugSnapshot switched = Frame(session);
        await Assert.That(switched.Tabs!.ActiveTabId).IsEqualTo("s2");
        await Assert.That(switched.Tabs.ActiveSessionId).IsEqualTo("s2");
        await Assert.That(switched.Sidebar.SessionId).IsEqualTo("s2");
        UiDebugNode activeTab = Flatten(switched.Tree).Single(
            n => n.Path == "/panel/chat.tabs/tab/1" && n.Kind == "tab");
        await Assert.That(activeTab.Role).IsEqualTo("active");
        await Assert.That(activeTab.Focused).IsTrue();

        UiDebugNode closeX = Flatten(switched.Tree).Single(
            n => n.Role == "tab.close" && n.Path.StartsWith("/panel/chat.tabs/tab/1/", StringComparison.Ordinal));
        Step(session, new UiDebugStep(
            "mouse",
            Type: "click",
            X: closeX.Rect.X,
            Y: closeX.Rect.Y));
        UiDebugSnapshot closed = Frame(session);
        await Assert.That(closed.Tabs!.Items.Count).IsEqualTo(1);
        await Assert.That(closed.Tabs.Items.Any(t => t.SessionId == "s2")).IsFalse();
        await Assert.That(closed.Tabs.ActiveSessionId).IsEqualTo("s1");
    }

    [Test]
    public async Task Invariant_RunningMascotIsNeverSleepingAcross100Ticks()
    {
        using var session = new UiDebugSession(new UiDebugScenario(
            Cols: 140,
            Rows: 40,
            Chrome: true,
            IncludeSidebar: true,
            IncludeTabStrip: false,
            Mascot: "footer"));
        Step(session, new UiDebugStep("status", Text: "running"));
        UiDebugSnapshot first = Frame(session);
        await Assert.That(first.Status.Mode).IsEqualTo("Running");
        await Assert.That(first.Status.Mascot).IsNotNull();
        await Assert.That(first.Status.Mascot!.Present).IsTrue();
        await Assert.That(first.Status.Mascot.Sleeping).IsFalse();

        for (int i = 0; i < 100; i++)
        {
            Step(session, new UiDebugStep("tick", Ms: 1000));
            UiDebugSnapshot snapshot = Frame(session);
            await Assert.That(snapshot.Status.Mode).IsEqualTo("Running");
            await Assert.That(snapshot.Status.Mascot!.Sleeping).IsFalse();
            await Assert.That(snapshot.Status.Mascot.Mood).IsNotEqualTo("Sleeping");
        }
    }

    [Test]
    public async Task Invariant_GfmTableRendersAsAlignedTableBlock()
    {
        const string answer = """
            Compare both rows:

            | Name | Score |
            | :--- | ---: |
            | alpha | 1 |
            | beta | 22 |
            """;
        var scenario = new UiDebugScenario(
            Cols: 120,
            Rows: 36,
            Chrome: true,
            IncludeSidebar: false,
            Grid: true,
            CellGrid: true,
            Steps:
            [
                new UiDebugStep(
                    "history",
                    Messages:
                    [
                        new UiDebugMessage("user", "show the table", "u1"),
                        new UiDebugMessage("assistant", answer, "a1"),
                    ]),
                new UiDebugStep("frame"),
            ]);
        IReadOnlyList<UiDebugSnapshot> frames = Run(scenario);
        UiDebugSnapshot snapshot = frames[0];
        UiDebugTimelineBlock table = snapshot.Timeline.Blocks.Single(b => b.Kind == "table");
        await Assert.That(table.Table).IsNotNull();
        await Assert.That(table.Table!.Headers).IsEquivalentTo(new[] { "Name", "Score" });
        await Assert.That(table.Table.Rows.Count).IsEqualTo(2);
        await Assert.That(table.Table.Alignments).IsEquivalentTo(new[] { "Left", "Right" });
        await Assert.That(table.Table.RawText).Contains("| Name | Score |");

        string[] rows = snapshot.Grid!.ToArray();
        await Assert.That(rows.Any(r => r.Contains('┌') && r.Contains('┐'))).IsTrue();
        await Assert.That(rows.Any(r => r.Contains('├') && r.Contains('┤'))).IsTrue();
        await Assert.That(rows.Any(r => r.Contains('└') && r.Contains('┘'))).IsTrue();
        await Assert.That(rows.Any(r => r.Contains("| Name | Score |"))).IsFalse();
        string headerRow = rows.Single(r => r.Contains("Name") && r.Contains("Score"));
        string alphaRow = rows.Single(r => r.Contains("alpha"));
        string betaRow = rows.Single(r => r.Contains("beta"));
        await Assert.That(PipeIndexes(betaRow)).IsEquivalentTo(PipeIndexes(alphaRow));
        await Assert.That(PipeIndexes(alphaRow)).IsEquivalentTo(PipeIndexes(headerRow));

        UiDebugNode tableNode = Flatten(snapshot.Tree).Single(n => n.Kind == "table");
        await Assert.That(tableNode.Role).IsEqualTo("table");
        string line = UiDebugSnapshotJson.Serialize(snapshot);
        await Assert.That(line).Contains("\"kind\":\"table\"");
        await Assert.That(line).Contains("\"table\":{");
    }

    [Test]
    public async Task Invariant_ConnectionLostRowHasNoOrphanRightBorder()
    {
        var scenario = new UiDebugScenario(
            Cols: 120,
            Rows: 30,
            Chrome: true,
            IncludeSidebar: false,
            Grid: true,
            CellGrid: true,
            Steps:
            [
                new UiDebugStep("system", Text: "⚠ connection lost — reconnecting…"),
                new UiDebugStep("frame"),
            ]);
        IReadOnlyList<UiDebugSnapshot> frames = Run(scenario);
        UiDebugSnapshot snapshot = frames[0];
        UiDebugTimelineBlock notice = snapshot.Timeline.Blocks.Single(b => b.Kind == "system");
        await Assert.That(notice.ScreenRect).IsNotNull();
        UiDebugRect rect = notice.ScreenRect!.Value;
        string row = snapshot.Grid![rect.Y];
        await Assert.That(row).Contains("connection lost");
        int rightX = rect.X + rect.Width - 1;
        for (int y = rect.Y; y < rect.Y + rect.Height; y++)
        {
            UiDebugCell cell = snapshot.CellGrid!.Single(c => c.X == rightX && c.Y == y);
            await Assert.That(cell.Rune).IsNotEqualTo("▎");
            await Assert.That(cell.Rune).IsNotEqualTo("│");
        }
    }

    [Test]
    public async Task Invariant_OverlaysAndToastsNeverOverlapSidebarOrFooterText()
    {
        var scenario = new UiDebugScenario(
            Cols: 140,
            Rows: 40,
            Chrome: true,
            IncludeSidebar: true,
            Steps:
            [
                new UiDebugStep(
                    "history",
                    Messages:
                    [
                        new UiDebugMessage("user", "hello", "u1"),
                        new UiDebugMessage("assistant", "world", "a1"),
                    ]),
                new UiDebugStep("frame"),
                new UiDebugStep("toast", Text: "saved", Kind: "success"),
                new UiDebugStep("frame"),
                new UiDebugStep("openDialog", Title: "Confirm", Message: "Delete?"),
                new UiDebugStep("frame"),
                new UiDebugStep("closeDialog"),
                new UiDebugStep("settings"),
                new UiDebugStep("frame"),
            ]);
        IReadOnlyList<UiDebugSnapshot> frames = Run(scenario);
        await Assert.That(frames.Count).IsEqualTo(4);
        foreach (UiDebugSnapshot snapshot in frames)
        {
            UiDebugPanel sidebar = snapshot.Panels.Single(p => p.Kind == "sidebar" && p.Visible);
            UiDebugPanel footer = snapshot.Panels.Single(p => p.Kind == "status" && p.Visible);
            foreach (UiDebugOverlay layer in snapshot.Overlays.Layers)
            {
                if (!layer.Visible)
                {
                    continue;
                }

                if (layer.Id == "settings")
                {
                    await Assert.That(layer.IsModal).IsTrue();
                    await Assert.That(layer.Bounds.Width).IsGreaterThan(0);
                    await Assert.That(layer.Bounds.Height).IsGreaterThan(0);
                    continue;
                }

                await Assert.That(Intersects(layer.Bounds, sidebar.ContentRect)).IsFalse()
                    .Because($"overlay {layer.Id} overlaps sidebar text");
                await Assert.That(Intersects(layer.Bounds, footer.ContentRect)).IsFalse()
                    .Because($"overlay {layer.Id} overlaps footer text");
            }

            if (snapshot.Toasts.Visible)
            {
                await Assert.That(Intersects(snapshot.Toasts.Bounds, sidebar.ContentRect)).IsFalse();
                await Assert.That(Intersects(snapshot.Toasts.Bounds, footer.ContentRect)).IsFalse();
            }
        }
    }

    [Test]
    public async Task Invariant_PaletteNeverOverlapsTopModal()
    {
        var scenario = new UiDebugScenario(
            Cols: 120,
            Rows: 30,
            Chrome: true,
            IncludeSidebar: false,
            Steps:
            [
                new UiDebugStep("openPalette", Options: ["one", "two"]),
                new UiDebugStep("frame"),
                new UiDebugStep("settings"),
                new UiDebugStep("frame"),
                new UiDebugStep("closeSettings"),
                new UiDebugStep("openPalette", Options: ["one", "two"]),
                new UiDebugStep("openDialog", Title: "Confirm", Message: "Delete?"),
                new UiDebugStep("frame"),
            ]);
        IReadOnlyList<UiDebugSnapshot> frames = Run(scenario);
        await Assert.That(frames.Count).IsEqualTo(3);
        await Assert.That(frames[0].Overlays.Layers.Any(l => l.Id == "palette")).IsTrue();

        foreach (UiDebugSnapshot frame in frames.Skip(1))
        {
            await Assert.That(frame.Overlays.TopModal).IsNotNull();
            await Assert.That(frame.Overlays.Layers.Any(l => l.Id == "palette"))
                .IsFalse()
                .Because("an active modal must never be covered by a stale command palette");
        }
    }

    [Test]
    public async Task Invariant_ClickingCodeCopyCopiesCodeAndRaisesToast()
    {
        const string answer = """
            Here is the fix:

            ```cs
            int answer = 42;
            ```
            """;
        using var session = new UiDebugSession(new UiDebugScenario(
            Cols: 120,
            Rows: 30,
            Chrome: true,
            IncludeSidebar: false,
            CellGrid: true,
            Provider: "kilocode",
            Model: "test/model",
            Agent: "code",
            Steps: Array.Empty<UiDebugStep>()));
        Step(session, new UiDebugStep(
            "history",
            Messages:
            [
                new UiDebugMessage("user", "show code", "u1"),
                new UiDebugMessage("assistant", answer, "a1"),
            ]));
        UiDebugSnapshot before = Frame(session);
        UiDebugNode copyNode = Flatten(before.Tree).Single(
            n => n.Kind == "button" && n.Role == "copy");
        await Assert.That(copyNode.HitRegion ?? string.Empty).Contains("copy");
        await Assert.That(copyNode.Text).IsEqualTo("[copy]");

        Step(session, new UiDebugStep(
            "mouse",
            Type: "click",
            X: copyNode.Rect.X + (copyNode.Rect.Width / 2),
            Y: copyNode.Rect.Y));
        UiDebugSnapshot after = Frame(session);
        await Assert.That(after.Clipboard).IsNotNull();
        await Assert.That(after.Clipboard!.Text).IsEqualTo("int answer = 42;");
        await Assert.That(after.Clipboard.Source).IsEqualTo("code-block");
        await Assert.That(after.Clipboard.Count).IsEqualTo(1);
        await Assert.That(after.Toasts.Active).IsEqualTo(1);
        await Assert.That(after.Toasts.Visible).IsTrue();
        await Assert.That(after.Toasts.Items[0].Message).Contains("скопировано");
        string line = UiDebugSnapshotJson.Serialize(after);
        await Assert.That(line).Contains("\"clipboard\"");
        await Assert.That(line).Contains("\"int answer = 42;\"");
    }

    [Test]
    public async Task Settings_OpensFromSlashKeyboardInputAndNavigates()
    {
        using var session = new UiDebugSession(new UiDebugScenario(
            Cols: 120,
            Rows: 30,
            Chrome: true,
            IncludeSidebar: true,
            Provider: "kilocode",
            Model: "test/model",
            Agent: "code",
            Steps: Array.Empty<UiDebugStep>()));
        foreach (char c in "/settings")
        {
            Step(session, new UiDebugStep("text", Text: c.ToString()));
        }

        Step(session, new UiDebugStep("key", Key: "enter"));
        UiDebugSnapshot opened = Frame(session);
        await Assert.That(opened.Settings).IsNotNull();
        await Assert.That(opened.Settings!.Open).IsTrue();
        await Assert.That(opened.Settings.PageTitle).IsEqualTo("General");
        await Assert.That(opened.Settings.PageCount).IsGreaterThan(1);
        await Assert.That(opened.Composer.Text).IsEqualTo(string.Empty);
        UiDebugNode overlay = Flatten(opened.Tree).Single(
            n => n.Path == "/overlay/settings" && n.Kind == "settings");
        await Assert.That(overlay.Modal).IsTrue();
        await Assert.That(Flatten(opened.Tree).Any(n => n.Text is { } t && t.Contains("Model", StringComparison.Ordinal))).IsTrue();

        Step(session, new UiDebugStep("key", Key: "down"));
        UiDebugSnapshot moved = Frame(session);
        await Assert.That(moved.Settings!.PageIndex).IsEqualTo(1);
        await Assert.That(moved.Settings.PageTitle).IsEqualTo("Appearance");
        Step(session, new UiDebugStep("key", Key: "right"));
        UiDebugSnapshot paged = Frame(session);
        await Assert.That(paged.Settings!.FocusOnControls).IsTrue();
        await Assert.That(paged.Settings.PageIndex).IsEqualTo(1);
        Step(session, new UiDebugStep("key", Key: "escape"));
        UiDebugSnapshot back = Frame(session);
        await Assert.That(back.Settings!.Open).IsTrue();
        await Assert.That(back.Settings.FocusOnControls).IsFalse();
        Step(session, new UiDebugStep("key", Key: "escape"));
        UiDebugSnapshot closed = Frame(session);
        await Assert.That(closed.Settings!.Open).IsFalse();
        await Assert.That(Flatten(closed.Tree).Any(n => n.Path == "/overlay/settings")).IsFalse();
    }

    [Test]
    public async Task Invariant_TreePathsTextAndCellOwnersAgreeWithRenderedGrid()
    {
        using var session = new UiDebugSession(new UiDebugScenario(
            Cols: 140,
            Rows: 40,
            Chrome: true,
            IncludeSidebar: true,
            IncludeTabStrip: true,
            Grid: true,
            CellGrid: true,
            Provider: "kilocode",
            Model: "test/model",
            Agent: "code",
            Steps: Array.Empty<UiDebugStep>()));
        Step(session, new UiDebugStep("openTab", SessionId: "s1", Title: "first", Active: true));
        Step(session, new UiDebugStep("openTab", SessionId: "s2", Title: "second", Active: false));
        Step(session, new UiDebugStep(
            "history",
            ContextWindow: 10000,
            Messages:
            [
                new UiDebugMessage("user", "inspect", "u1"),
                new UiDebugMessage("assistant", "done", "a1"),
            ]));
        Step(session, new UiDebugStep("stepFinish", InputTokens: 4300, OutputTokens: 100));
        Step(session, new UiDebugStep(
            "stats",
            InputTokens: 12400,
            OutputTokens: 5200,
            CostUsd: 0.0021,
            CacheRead: 9300,
            CacheWrite: 1200));
        Step(session, new UiDebugStep("toolStart", Id: "tc1", Tool: "edit", Args: "{\"path\":\"src/app.cs\"}"));
        Step(session, new UiDebugStep("toolEnd", Id: "tc1", Output: "patched 3 lines"));
        Step(session, new UiDebugStep("toast", Text: "saved", Kind: "success"));
        UiDebugSnapshot frame = Frame(session);
        AssertTreeInvariants(frame);

        Step(session, new UiDebugStep("settings"));
        UiDebugSnapshot settingsFrame = Frame(session);
        AssertTreeInvariants(settingsFrame);
        await Assert.That(Flatten(settingsFrame.Tree).Any(n => n.Path == "/overlay/settings")).IsTrue();
    }

    private static void AssertTreeInvariants(UiDebugSnapshot snapshot)
    {
        List<UiDebugNode> all = Flatten(snapshot.Tree);
        var paths = new HashSet<string>(StringComparer.Ordinal);
        foreach (UiDebugNode node in all)
        {
            if (!paths.Add(node.Path))
            {
                throw new InvalidOperationException("duplicate node path: " + node.Path);
            }

            if (!node.Path.StartsWith("/", StringComparison.Ordinal))
            {
                throw new InvalidOperationException("node path must be absolute: " + node.Path);
            }

            if (node.Rect.X < 0 || node.Rect.Y < 0
                || node.Rect.X + node.Rect.Width > snapshot.Cols
                || node.Rect.Y + node.Rect.Height > snapshot.Rows)
            {
                throw new InvalidOperationException("node rect escapes viewport: " + node.Path + " " + node.Rect);
            }

            if (node.ClipRect is { } clip
                && (node.Rect.X < clip.X || node.Rect.Y < clip.Y
                    || node.Rect.X + node.Rect.Width > clip.X + clip.Width
                    || node.Rect.Y + node.Rect.Height > clip.Y + clip.Height))
            {
                throw new InvalidOperationException("node rect escapes its clip: " + node.Path);
            }

            if (node.Text is { } text && snapshot.CellGrid is not null)
            {
                string actual = CellGridText(snapshot.CellGrid, node.Rect);
                if (!string.Equals(text, actual, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException(
                        "node text drifted from the rendered buffer at " + node.Path + ": '"
                        + text + "' != '" + actual + "'");
                }
            }
        }

        if (snapshot.CellGrid is { } cellGrid)
        {
            if (cellGrid.Count != snapshot.Cols * snapshot.Rows)
            {
                throw new InvalidOperationException("cell grid size mismatch");
            }

            var byPath = new Dictionary<string, UiDebugNode>(StringComparer.Ordinal);
            foreach (UiDebugNode node in all)
            {
                byPath[node.Path] = node;
            }

            foreach (UiDebugCell cell in cellGrid)
            {
                if (!byPath.TryGetValue(cell.NodePath, out UiDebugNode? owner))
                {
                    throw new InvalidOperationException("cell owner path is not in the tree: " + cell.NodePath);
                }

                if (!owner.Rect.Contains(cell.X, cell.Y))
                {
                    throw new InvalidOperationException("cell owner does not cover the cell: " + cell.NodePath);
                }
            }
        }
    }

    [Test]
    public async Task Invariant_SubAgentCardReplacesSeparateTaskCards_ForForegroundAndBackground()
    {
        using var session = new UiDebugSession(new UiDebugScenario(
            Cols: 120,
            Rows: 30,
            Chrome: true,
            IncludeSidebar: false,
            Grid: true,
            Model: "gpt-x",
            Provider: "test",
            Agent: "code",
            SessionId: "s1",
            Steps: Array.Empty<UiDebugStep>()));
        Step(session, new UiDebugStep("history", SessionId: "s1", Messages: [new UiDebugMessage("user", "run agents", "u1")]));

        Step(session, new UiDebugStep(
            "toolStart",
            Id: "task-fg",
            Tool: "task",
            Args: """{"agent":"explore","prompt":"look"}"""));
        Step(session, new UiDebugStep("subagentStart", Id: "sub-a", Name: "explore", Title: "gpt-a"));
        Step(session, new UiDebugStep("toolEnd", Id: "task-fg", Output: "done"));
        Step(session, new UiDebugStep("subagentTool", Id: "sub-a", Tool: "read", Detail: "src/a.cs", Ms: 120));
        Step(session, new UiDebugStep("subagentEnd", Id: "sub-a"));
        UiDebugSnapshot foreground = Frame(session);

        await Assert.That(foreground.Timeline.Blocks.Any(b => b.Kind == "sub-agent")).IsTrue();
        await Assert.That(foreground.Timeline.Blocks.Any(b => b.ToolName == "task")).IsFalse();
        string foregroundGrid = string.Join("\n", foreground.Grid!);
        await Assert.That(foregroundGrid).Contains("subagents (1)");
        await Assert.That(foregroundGrid).DoesNotContain("task [ok]");
        await Assert.That(foregroundGrid).DoesNotContain("✔ task");

        Step(session, new UiDebugStep(
            "toolStart",
            Id: "task-bg",
            Tool: "task",
            Args: """{"agent":"plan","prompt":"think","background":true}"""));
        Step(session, new UiDebugStep("toolEnd", Id: "task-bg", Output: "[started in background]"));
        Step(session, new UiDebugStep("subagentStart", Id: "sub-b", Name: "plan", Title: "gpt-b"));
        UiDebugSnapshot background = Frame(session);
        await Assert.That(background.Timeline.Blocks.Any(b => b.ToolName == "task")).IsFalse();
        await Assert.That(background.Timeline.Blocks.Any(b => b.Kind == "sub-agent")).IsTrue();
        string backgroundGrid = string.Join("\n", background.Grid!);
        await Assert.That(backgroundGrid).Contains("subagents (2)");
        await Assert.That(backgroundGrid).DoesNotContain("task [ok]");
    }

    [Test]
    public async Task Invariant_SubAgentHeader_AggregatesAllChildSteps_AndDoesNotShrinkOnDone()
    {
        using var session = new UiDebugSession(new UiDebugScenario(
            Cols: 120,
            Rows: 30,
            Chrome: true,
            IncludeSidebar: false,
            Grid: true,
            Model: "gpt-x",
            Provider: "test",
            Agent: "code",
            SessionId: "s1",
            Steps: Array.Empty<UiDebugStep>()));
        Step(session, new UiDebugStep("subagentStart", Id: "sub-a", Name: "explore", Title: "gpt-a"));
        Step(session, new UiDebugStep("stepFinish", SessionId: "sub-a", InputTokens: 20000, OutputTokens: 300));
        Step(session, new UiDebugStep("stepFinish", SessionId: "sub-a", InputTokens: 6900, OutputTokens: 200));
        UiDebugSnapshot running = Frame(session);
        string runningGrid = string.Join("\n", running.Grid!);
        await Assert.That(runningGrid).Contains("26.9K↑ 500↓");

        Step(session, new UiDebugStep(
            "subagentStats",
            Id: "sub-a",
            InputTokens: 2500,
            OutputTokens: 100,
            CostUsd: 0.0002));
        Step(session, new UiDebugStep("subagentEnd", Id: "sub-a"));
        UiDebugSnapshot done = Frame(session);
        string doneGrid = string.Join("\n", done.Grid!);
        await Assert.That(doneGrid).Contains("26.9K↑ 500↓");
        await Assert.That(doneGrid).Contains("1 done");
    }

    [Test]
    public async Task Invariant_ChildSubAgentStats_NeverOverwriteParentFooterCacheCostOrContext()
    {
        using var session = new UiDebugSession(new UiDebugScenario(
            Cols: 140,
            Rows: 40,
            Chrome: true,
            IncludeSidebar: true,
            Grid: true,
            Model: "gpt-x",
            Provider: "test",
            Agent: "code",
            SessionId: "s1",
            Steps: Array.Empty<UiDebugStep>()));
        Step(session, new UiDebugStep(
            "history",
            SessionId: "s1",
            ContextWindow: 10000,
            Messages:
            [
                new UiDebugMessage("user", "hello", "u1"),
                new UiDebugMessage("assistant", "ok", "a1"),
            ]));
        Step(session, new UiDebugStep("stepFinish", InputTokens: 4300, OutputTokens: 100));
        Step(session, new UiDebugStep(
            "stats",
            InputTokens: 12400,
            OutputTokens: 5200,
            CostUsd: 0.0021,
            CacheRead: 9300,
            CacheWrite: 1200));
        UiDebugSnapshot parent = Frame(session);
        await Assert.That(parent.Status.TokensIn).IsEqualTo(12400);
        await Assert.That(parent.Status.CachePercent).IsEqualTo(41);
        await Assert.That(parent.Status.CostUsd).IsEqualTo(0.0021);
        await Assert.That(parent.Status.ContextPercent).IsEqualTo(43);
        await Assert.That(parent.Status.CacheText ?? string.Empty).Contains("cache 41%");
        await Assert.That(parent.Status.CostText ?? string.Empty).Contains("$0.0021");
        await Assert.That(parent.Sidebar.TokensIn).IsEqualTo(12400);

        Step(session, new UiDebugStep("subagentStart", Id: "sub-a", Name: "explore", Title: "gpt-a"));
        Step(session, new UiDebugStep("stepFinish", SessionId: "sub-a", InputTokens: 200, OutputTokens: 50));
        Step(session, new UiDebugStep(
            "stats",
            SessionId: "sub-a",
            InputTokens: 2500,
            OutputTokens: 90,
            CostUsd: 0.0001,
            CacheRead: 0,
            CacheWrite: 0));
        Step(session, new UiDebugStep("subagentEnd", Id: "sub-a"));
        UiDebugSnapshot afterChild = Frame(session);

        await Assert.That(afterChild.Status.TokensIn).IsEqualTo(12400);
        await Assert.That(afterChild.Status.TokensOut).IsEqualTo(5200);
        await Assert.That(afterChild.Status.CachePercent).IsEqualTo(41);
        await Assert.That(afterChild.Status.CostUsd).IsEqualTo(0.0021);
        await Assert.That(afterChild.Status.ContextPercent).IsEqualTo(43);
        await Assert.That(afterChild.Status.RowText).Contains("cache 41%");
        await Assert.That(afterChild.Status.RowText).Contains("$0.0021");
        await Assert.That(afterChild.Sidebar.TokensIn).IsEqualTo(12400);
        await Assert.That(afterChild.Sidebar.CacheHitPercent).IsEqualTo(41);
        await Assert.That(Math.Abs(afterChild.Sidebar.CostUsd - 0.0021)).IsLessThan(1e-9);
    }

    [Test]
    public async Task Invariant_HardwareCursor_IsHiddenAndParked_InTranscriptAndNonInputOverlays()
    {
        using var session = new UiDebugSession(new UiDebugScenario(
            Cols: 120,
            Rows: 30,
            Chrome: true,
            IncludeSidebar: false,
            Grid: true,
            Model: "gpt-x",
            Provider: "test",
            Agent: "code",
            SessionId: "s1",
            Steps: Array.Empty<UiDebugStep>()));
        Step(session, new UiDebugStep("subagentStart", Id: "sub-a", Name: "explore", Title: "gpt-a"));
        Step(session, new UiDebugStep("subagentTranscript", Id: "sub-a", Text: "AGE"));
        UiDebugSnapshot list = Frame(session);
        await Assert.That(list.HardwareCursor.HasValue).IsTrue();
        UiDebugHardwareCursor listCursor = list.HardwareCursor.GetValueOrDefault();
        await Assert.That(listCursor.Hidden).IsTrue();
        Step(session, new UiDebugStep("key", Key: "enter"));
        UiDebugSnapshot transcript = Frame(session);
        UiDebugHardwareCursor transcriptCursor = transcript.HardwareCursor.GetValueOrDefault();
        await Assert.That(transcript.HardwareCursor.HasValue).IsTrue();
        await Assert.That(transcriptCursor.Hidden).IsTrue();
        await Assert.That(transcriptCursor.Parked).IsTrue();
        await Assert.That(transcriptCursor.X ?? 0).IsEqualTo(0);
        await Assert.That(transcriptCursor.Y ?? 0).IsEqualTo(0);

        Step(session, new UiDebugStep("key", Key: "escape"));
        Step(session, new UiDebugStep("openDialog", Title: "Confirm", Message: "Delete?"));
        UiDebugSnapshot dialog = Frame(session);
        UiDebugHardwareCursor dialogCursor = dialog.HardwareCursor.GetValueOrDefault();
        await Assert.That(dialog.HardwareCursor.HasValue).IsTrue();
        await Assert.That(dialogCursor.Hidden).IsTrue();
        await Assert.That(dialogCursor.Parked).IsTrue();
        await Assert.That(dialogCursor.X ?? 0).IsEqualTo(0);
        await Assert.That(dialogCursor.Y ?? 0).IsEqualTo(0);

        Step(session, new UiDebugStep("closeDialog"));
        Step(session, new UiDebugStep("settings"));
        UiDebugSnapshot settings = Frame(session);
        UiDebugHardwareCursor settingsCursor = settings.HardwareCursor.GetValueOrDefault();
        await Assert.That(settings.HardwareCursor.HasValue).IsTrue();
        await Assert.That(settingsCursor.Hidden).IsTrue();
        await Assert.That(settingsCursor.Parked).IsTrue();
        await Assert.That(settingsCursor.X ?? 0).IsEqualTo(0);
        await Assert.That(settingsCursor.Y ?? 0).IsEqualTo(0);

        Step(session, new UiDebugStep("closeSettings"));
        Step(session, new UiDebugStep("openPalette", Options: ["one", "two"]));
        UiDebugSnapshot palette = Frame(session);
        UiDebugHardwareCursor paletteCursor = palette.HardwareCursor.GetValueOrDefault();
        await Assert.That(palette.HardwareCursor.HasValue).IsTrue();
        await Assert.That(paletteCursor.Hidden).IsTrue();
        await Assert.That(paletteCursor.Parked).IsTrue();
        await Assert.That(paletteCursor.X ?? 0).IsEqualTo(0);
        await Assert.That(paletteCursor.Y ?? 0).IsEqualTo(0);
    }

    private static string CellGridText(IReadOnlyList<UiDebugCell> cells, UiDebugRect rect)
    {
        var map = new Dictionary<(int X, int Y), UiDebugCell>(cells.Count);
        foreach (UiDebugCell cell in cells)
        {
            map[(cell.X, cell.Y)] = cell;
        }

        var builder = new System.Text.StringBuilder();
        for (int y = rect.Y; y < rect.Y + rect.Height; y++)
        {
            if (y > rect.Y)
            {
                builder.Append('\n');
            }

            for (int x = rect.X; x < rect.X + rect.Width; x++)
            {
                if (map.TryGetValue((x, y), out UiDebugCell? cell) && cell.Width != 0)
                {
                    builder.Append(cell.Rune);
                }
            }
        }

        return builder.ToString().TrimEnd();
    }

    private static int[] PipeIndexes(string row)
    {
        var indexes = new List<int>();
        for (int i = 0; i < row.Length; i++)
        {
            if (row[i] == '│')
            {
                indexes.Add(i);
            }
        }

        return indexes.ToArray();
    }
}
