using System.Diagnostics;
using System.Text.Json;
using Harbor.Abstractions.Lsp;
using Harbor.Lsp;
using Microsoft.Extensions.Logging.Abstractions;

namespace Harbor.Lsp.Tests;

/// <summary>
///     Bounded wait for <c>publishDiagnostics</c> after a change: the sink
///     tracks a per-file publication sequence, and the manager waits for a
///     newer publication without ever parking an edit indefinitely.
/// </summary>
[NotInParallel("lsp")]
public class LspDiagnosticsWaitTests
{
    private const string DelayedServerScript = """
        import sys, json, time

        def read_frame():
            headers = {}
            while True:
                line = sys.stdin.buffer.readline()
                if line in (b"\r\n", b"\n", b""):
                    if not line and not headers:
                        sys.exit(0)
                    break
                k, _, v = line.decode("ascii").partition(":")
                headers[k.strip().lower()] = v.strip()
            n = int(headers["content-length"])
            return json.loads(sys.stdin.buffer.read(n))

        def write_frame(obj):
            body = json.dumps(obj).encode("utf-8")
            sys.stdout.buffer.write(("Content-Length: %d\r\n\r\n" % len(body)).encode("ascii"))
            sys.stdout.buffer.write(body)
            sys.stdout.buffer.flush()

        MODE = sys.argv[1] if len(sys.argv) > 1 else "delayed"

        while True:
            msg = read_frame()
            method = msg.get("method")
            mid = msg.get("id")
            if method == "initialize":
                write_frame({"jsonrpc": "2.0", "id": mid, "result": {"capabilities": {}}})
            elif method == "textDocument/didOpen":
                uri = msg["params"]["textDocument"]["uri"]
                write_frame({"jsonrpc": "2.0", "method": "textDocument/publishDiagnostics",
                             "params": {"uri": uri, "diagnostics": [
                                 {"range": {"start": {"line": 0, "character": 0},
                                            "end": {"line": 0, "character": 1}},
                                  "severity": 1, "source": "fake", "message": "initial"}]}})
            elif method == "textDocument/didChange" and MODE == "delayed":
                time.sleep(0.2)
                uri = msg["params"]["textDocument"]["uri"]
                write_frame({"jsonrpc": "2.0", "method": "textDocument/publishDiagnostics",
                             "params": {"uri": uri, "diagnostics": [
                                 {"range": {"start": {"line": 0, "character": 0},
                                            "end": {"line": 0, "character": 1}},
                                  "severity": 1, "source": "fake", "message": "after change"}]}})
            elif method == "shutdown":
                write_frame({"jsonrpc": "2.0", "id": mid, "result": None})
            elif method == "exit":
                sys.exit(0)
        """;

    private static LspNotificationEventArgs Publish(string uri, string message)
    {
        string json = """
            {"uri":"__URI__","diagnostics":[
              {"range":{"start":{"line":0,"character":0},"end":{"line":0,"character":1}},
               "severity":1,"source":"fake","message":"__MESSAGE__"}]}
            """
            .Replace("__URI__", uri, StringComparison.Ordinal)
            .Replace("__MESSAGE__", message, StringComparison.Ordinal);
        using var doc = JsonDocument.Parse(json);
        return new LspNotificationEventArgs("textDocument/publishDiagnostics", doc.RootElement.Clone());
    }

    [Test]
    public async Task Sink_WaitForPublish_ReturnsTrue_WhenDelayedPublishArrives()
    {
        var sink = new LspDiagnosticSink("fake", NullLogger.Instance);
        string file = LspServerSession.FromUri("file:///tmp/wait.ts");
        long before = sink.GetSequence(file);

        Task<bool> wait = sink.WaitForPublishAsync(file, before, TimeSpan.FromSeconds(2));
        _ = Task.Run(async () =>
        {
            await Task.Delay(50);
            sink.HandleNotification(Publish("file:///tmp/wait.ts", "later"));
        });

        bool published = await wait;

        await Assert.That(published).IsTrue();
        await Assert.That(sink.GetDiagnostics(file)[0].Message).IsEqualTo("later");
    }

    [Test]
    public async Task Sink_WaitForPublish_ReturnsFalse_OnTimeout()
    {
        var sink = new LspDiagnosticSink("fake", NullLogger.Instance);
        string file = LspServerSession.FromUri("file:///tmp/timeout.ts");
        var sw = Stopwatch.StartNew();

        bool published = await sink.WaitForPublishAsync(file, 0, TimeSpan.FromMilliseconds(50));
        sw.Stop();

        await Assert.That(published).IsFalse();
        await Assert.That(sw.Elapsed).IsLessThan(TimeSpan.FromSeconds(2));
    }

    [Test]
    [Timeout(30_000)]
    public async Task Manager_NotifyChange_WaitsForDelayedPublish()
    {
        Skip.Unless(
            TestPaths.FindOnPath("python3") is not null,
            "python3 is not on PATH — fake LSP server cannot run.");

        string scriptPath = Harbor.TestKit.TestTempDirs.NewFilePath("harbor-wait-lsp", ".py");
        string workspace = Harbor.TestKit.TestTempDirs.NewDirectory("harbor-wait-ws");
        Directory.CreateDirectory(workspace);
        string filePath = Path.Combine(workspace, "a.wait");
        await File.WriteAllTextAsync(scriptPath, DelayedServerScript);

        try
        {
            var definition = new LspServerDefinition(
                "wait", "Wait", "python3", [scriptPath, "delayed"], [".wait"]);
            await using var manager = new LspManager(NullLogger<LspManager>.Instance, [definition]);

            await manager.OpenFileAsync(filePath, "const x = 1;");
            await WaitForMessageAsync(manager, filePath, "initial", TimeSpan.FromSeconds(10));

            await manager.NotifyChangeAsync(filePath, "const x = 2;");

            IReadOnlyList<LspDiagnostic> diagnostics = await manager.GetDiagnosticsAsync(filePath);
            await Assert.That(diagnostics.Count).IsEqualTo(1);
            await Assert.That(diagnostics[0].Message).IsEqualTo("after change");
        }
        finally
        {
            Cleanup(scriptPath, workspace);
        }
    }

    [Test]
    [Timeout(30_000)]
    public async Task Manager_NotifyChange_WithoutPublish_IsBounded()
    {
        Skip.Unless(
            TestPaths.FindOnPath("python3") is not null,
            "python3 is not on PATH — fake LSP server cannot run.");

        string scriptPath = Harbor.TestKit.TestTempDirs.NewFilePath("harbor-silent-lsp", ".py");
        string workspace = Harbor.TestKit.TestTempDirs.NewDirectory("harbor-silent-ws");
        Directory.CreateDirectory(workspace);
        string filePath = Path.Combine(workspace, "a.wait");
        await File.WriteAllTextAsync(scriptPath, DelayedServerScript);

        try
        {
            var definition = new LspServerDefinition(
                "silent", "Silent", "python3", [scriptPath, "silent"], [".wait"]);
            await using var manager = new LspManager(NullLogger<LspManager>.Instance, [definition]);

            await manager.OpenFileAsync(filePath, "const x = 1;");
            await WaitForMessageAsync(manager, filePath, "initial", TimeSpan.FromSeconds(10));

            var sw = Stopwatch.StartNew();
            await manager.NotifyChangeAsync(filePath, "const x = 2;");
            sw.Stop();

            await Assert.That(sw.Elapsed).IsLessThan(TimeSpan.FromSeconds(5));
            IReadOnlyList<LspDiagnostic> diagnostics = await manager.GetDiagnosticsAsync(filePath);
            await Assert.That(diagnostics[0].Message).IsEqualTo("initial");
        }
        finally
        {
            Cleanup(scriptPath, workspace);
        }
    }

    [Test]
    public async Task Manager_NotifyChange_WithoutSession_ReturnsWithoutWaiting()
    {
        var definition = new LspServerDefinition(
            "nosession", "NoSession", "harbor-no-such-lsp-binary", [], [".ns"]);
        await using var manager = new LspManager(NullLogger<LspManager>.Instance, [definition]);

        var sw = Stopwatch.StartNew();
        await manager.NotifyChangeAsync("/x/a.ns", "text");
        sw.Stop();

        await Assert.That(sw.Elapsed).IsLessThan(TimeSpan.FromSeconds(2));
        IReadOnlyList<LspDiagnostic> diagnostics = await manager.GetDiagnosticsAsync("/x/a.ns");
        await Assert.That(diagnostics).IsEmpty();
    }

    private static async Task WaitForMessageAsync(
        LspManager manager, string filePath, string message, TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            IReadOnlyList<LspDiagnostic> diagnostics = await manager.GetDiagnosticsAsync(filePath);
            if (diagnostics.Count > 0 && diagnostics[0].Message == message)
            {
                return;
            }

            await Task.Delay(25);
        }

        throw new TimeoutException($"Diagnostics '{message}' did not arrive for {filePath}.");
    }

    private static void Cleanup(string scriptPath, string workspace)
    {
        try
        {
            File.Delete(scriptPath);
        }
        catch (IOException)
        {
            // best-effort cleanup
        }

        try
        {
            if (Directory.Exists(workspace))
            {
                Directory.Delete(workspace, recursive: true);
            }
        }
        catch (IOException)
        {
            // best-effort cleanup
        }
    }
}
