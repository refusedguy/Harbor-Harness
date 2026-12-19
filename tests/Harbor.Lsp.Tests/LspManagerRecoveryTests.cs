using Harbor.Abstractions.Lsp;
using Harbor.Lsp;
using Microsoft.Extensions.Logging.Abstractions;

namespace Harbor.Lsp.Tests;

/// <summary>
///     HC-19: a dead session is evicted so the next open respawns, and a
///     cancelled start does not permanently latch the language unavailable.
/// </summary>
[NotInParallel("lsp")]
public class LspManagerRecoveryTests
{
    private const string FakeServerScript = """
        import json, os, sys, time

        LOG = sys.argv[1]
        MODE = sys.argv[2]
        GATE = sys.argv[3] if len(sys.argv) > 3 else ""

        if MODE == "gate":
            while not os.path.exists(GATE):
                time.sleep(0.02)

        with open(LOG, "a", encoding="utf-8") as sink:
            sink.write("start {}\n".format(os.getpid()))

        stdin = sys.stdin.buffer
        stdout = sys.stdout.buffer

        def read_exact(amount):
            chunks = []
            left = amount
            while left:
                block = stdin.read(left)
                if not block:
                    raise SystemExit(0)
                chunks.append(block)
                left -= len(block)
            return b"".join(chunks)

        def receive():
            size = -1
            while True:
                row = stdin.readline()
                if not row:
                    raise SystemExit(0)
                if row in (b"\r\n", b"\n"):
                    if size < 0:
                        raise SystemExit(0)
                    return json.loads(read_exact(size))
                label, _, rest = row.partition(b":")
                if label.strip().lower() == b"content-length":
                    size = int(rest.strip())

        def send(payload):
            raw = json.dumps(payload, separators=(",", ":")).encode("utf-8")
            stdout.write(("Content-Length: %d\r\n\r\n" % len(raw)).encode("ascii") + raw)
            stdout.flush()

        while True:
            request = receive()
            verb = request.get("method")
            token = request.get("id")
            if verb == "initialize":
                send({"jsonrpc": "2.0", "id": token, "result": {"capabilities": {}}})
            elif verb == "initialized" and MODE == "exit":
                raise SystemExit(0)
            elif verb == "shutdown":
                send({"jsonrpc": "2.0", "id": token, "result": None})
            elif verb == "exit":
                raise SystemExit(0)
        """;

    [Test]
    [Timeout(30_000)]
    public async Task Disconnect_ThenReopen_RespawnsNewServerProcess()
    {
        Skip.Unless(
            TestPaths.FindOnPath("python3") is not null,
            "python3 is not on PATH — fake LSP server cannot run.");

        string scriptPath = Harbor.TestKit.TestTempDirs.NewFilePath("harbor-recovery-lsp", ".py");
        string logPath = Harbor.TestKit.TestTempDirs.NewFilePath("harbor-recovery-log", ".txt");
        string workspace = Harbor.TestKit.TestTempDirs.NewDirectory("harbor-recovery-ws");
        Directory.CreateDirectory(workspace);
        string filePath = Path.Combine(workspace, "a.rec");
        await File.WriteAllTextAsync(scriptPath, FakeServerScript);

        try
        {
            var definition = new LspServerDefinition("recover", "Recover", "python3", [scriptPath, logPath, "exit"], [".rec"]);
            await using var manager = new LspManager(NullLogger<LspManager>.Instance, [definition]);

            await manager.OpenFileAsync(filePath, "text");
            string[] first = await WaitForLinesAsync(logPath, 1, TimeSpan.FromSeconds(5));
            await Assert.That(first.Length).IsGreaterThanOrEqualTo(1);
            await Task.Delay(300);

            await manager.OpenFileAsync(filePath, "text again");
            string[] second = await WaitForLinesAsync(logPath, 2, TimeSpan.FromSeconds(5));
            await Assert.That(second.Length).IsGreaterThanOrEqualTo(2)
                .Because("a dead session must be evicted so the next open spawns a fresh server process");
        }
        finally
        {
            Cleanup(scriptPath, logPath, workspace);
        }
    }

    [Test]
    [Timeout(30_000)]
    public async Task CancelledStart_DoesNotLatchUnavailable_NextOpenSucceeds()
    {
        Skip.Unless(
            TestPaths.FindOnPath("python3") is not null,
            "python3 is not on PATH — fake LSP server cannot run.");

        string scriptPath = Harbor.TestKit.TestTempDirs.NewFilePath("harbor-gated-lsp", ".py");
        string logPath = Harbor.TestKit.TestTempDirs.NewFilePath("harbor-gated-log", ".txt");
        string gatePath = Harbor.TestKit.TestTempDirs.NewFilePath("harbor-gated-gate", ".flag");
        string workspace = Harbor.TestKit.TestTempDirs.NewDirectory("harbor-gated-ws");
        Directory.CreateDirectory(workspace);
        string filePath = Path.Combine(workspace, "a.gate");
        await File.WriteAllTextAsync(scriptPath, FakeServerScript);

        try
        {
            var definition = new LspServerDefinition("gated", "Gated", "python3", [scriptPath, logPath, "gate", gatePath], [".gate"]);
            await using var manager = new LspManager(NullLogger<LspManager>.Instance, [definition]);

            bool cancelled = false;
            using (var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300)))
            {
                try
                {
                    await manager.OpenFileAsync(filePath, "text", cts.Token);
                }
                catch (OperationCanceledException)
                {
                    cancelled = true;
                }
            }

            await Assert.That(cancelled).IsTrue()
                .Because("caller cancellation during the initialize handshake must travel on");

            await File.WriteAllTextAsync(gatePath, "go");
            await manager.OpenFileAsync(filePath, "text after cancel");

            string[] lines = await WaitForLinesAsync(logPath, 1, TimeSpan.FromSeconds(10));
            await Assert.That(lines.Length).IsGreaterThanOrEqualTo(1)
                .Because("a cancelled start must not latch the language unavailable; a later open must spawn");
        }
        finally
        {
            Cleanup(scriptPath, logPath, workspace, gatePath);
        }
    }

    private static async Task<string[]> WaitForLinesAsync(string path, int minLines, TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (File.Exists(path))
            {
                string[] lines = await File.ReadAllLinesAsync(path);
                if (lines.Length >= minLines)
                {
                    return lines;
                }
            }

            await Task.Delay(50);
        }

        return File.Exists(path) ? await File.ReadAllLinesAsync(path) : [];
    }

    private static void Cleanup(string scriptPath, string logPath, string workspace, string? gatePath = null)
    {
        TryDelete(scriptPath);
        TryDelete(logPath);
        if (gatePath is not null)
        {
            TryDelete(gatePath);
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
            // best-effort cleanup of a temp workspace
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
            // best-effort cleanup of a temp file
        }
    }
}
