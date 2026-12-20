using Harbor.Abstractions.Models;
using Harbor.Storage.Sqlite;
using Harbor.TestKit;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace Harbor.Storage.Tests;

/// <summary>
///     SQLite connection and PRAGMA behavior: WAL is applied once per database
///     at initialization, per-connection PRAGMAs are applied once per physical
///     pooled handle and survive pooled reuse, and a fresh handle gets them again.
/// </summary>
[ParallelLimiter<SqliteStoreLimit>]
public class SqliteSessionStorePragmaTests
{
    private static string NewTempDbPath() =>
        Path.Combine(Path.GetTempPath(), $"harbor-sqlite-pragma-{Guid.NewGuid():N}.db");

    private static SqliteSessionStore Create(out string dbPath)
    {
        dbPath = NewTempDbPath();
        return new SqliteSessionStore(dbPath, NullLogger<SqliteSessionStore>.Instance);
    }

    private static void Cleanup(string dbPath)
    {
        SqliteConnection.ClearAllPools();
        if (File.Exists(dbPath)) File.Delete(dbPath);
    }

    private static string Scalar(SqliteConnection conn, string pragma)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = pragma;
        return cmd.ExecuteScalar()?.ToString() ?? string.Empty;
    }

    private static async Task AssertStorePragmasAsync(SqliteSessionStore store)
    {
        using var conn = store.OpenConnection();

        await Assert.That(Scalar(conn, "PRAGMA journal_mode")).IsEqualTo("wal");
        await Assert.That(Scalar(conn, "PRAGMA synchronous")).IsEqualTo("1"); // NORMAL
        await Assert.That(Scalar(conn, "PRAGMA busy_timeout")).IsEqualTo("5000");
        await Assert.That(Scalar(conn, "PRAGMA cache_size")).IsEqualTo("-8000");
        await Assert.That(Scalar(conn, "PRAGMA foreign_keys")).IsEqualTo("1");
    }

    [Test]
    public async Task OpenConnection_AppliesPragmas_AndReappliesOnFreshPooledHandle()
    {
        var store = Create(out string dbPath);
        try
        {
            var created = await store.CreateAsync("/proj", "code", "p", "m");
            await Assert.That(created).IsSuccessful();

            await AssertStorePragmasAsync(store);
            // A second open reuses the pooled physical handle; values must persist.
            await AssertStorePragmasAsync(store);

            // Clearing the provider pool forces a fresh physical handle; the
            // first-use path must apply the PRAGMAs again.
            SqliteConnection.ClearAllPools();
            await AssertStorePragmasAsync(store);

            // WAL is persistent in the database file, so an independent
            // connection observes it without running the store's PRAGMAs.
            using (var independent = new SqliteConnection($"Data Source={dbPath}"))
            {
                independent.Open();
                await Assert.That(Scalar(independent, "PRAGMA journal_mode")).IsEqualTo("wal");
            }
        }
        finally
        {
            Cleanup(dbPath);
        }
    }

    /// <summary>
    ///     Documents and stress-tests the per-handle PRAGMA cache assumption:
    ///     synchronous/busy_timeout/cache_size/foreign_keys are connection-local
    ///     and stay attached to the pooled native handle; deactivating the pool
    ///     re-applies them on the next fresh handle; another connection changing
    ///     its own PRAGMAs cannot affect the store's handles. WAL is file-level
    ///     and is set once during initialization, so an external actor flipping
    ///     it is outside this cache's contract.
    /// </summary>
    [Test]
    public async Task PragmaCache_Stress_SurvivesPoolDeactivation_AndExternalPragmaChanges()
    {
        var store = Create(out string dbPath);
        try
        {
            Session created = (await store.CreateAsync("/proj", "code", "p", "m")).Value;
            const int rounds = 6;
            const int workers = 4;
            const int messagesPerWorker = 4;

            for (int round = 0; round < rounds; round++)
            {
                // Another connection changes only its own per-connection PRAGMAs.
                // These must never leak into the store's pooled handles; Pooling=False
                // keeps this probe on a separate native handle so it cannot share the
                // store's pooled connection.
                using (var external = new SqliteConnection($"Data Source={dbPath};Pooling=False"))
                {
                    external.Open();
                    using var change = external.CreateCommand();
                    change.CommandText = """
                        PRAGMA cache_size = -1234;
                        PRAGMA busy_timeout = 17;
                        PRAGMA foreign_keys = OFF;
                        PRAGMA synchronous = OFF;
                        """;
                    change.ExecuteNonQuery();
                    await Assert.That(Scalar(external, "PRAGMA cache_size")).IsEqualTo("-1234");
                }

                Task[] tasks = new Task[workers];
                for (int w = 0; w < workers; w++)
                {
                    int worker = w;
                    tasks[w] = Task.Run(async () =>
                    {
                        for (int m = 0; m < messagesPerWorker; m++)
                        {
                            var appended = await store.AppendMessageAsync(
                                created.Id,
                                TestMessages.User(
                                    $"round {round} worker {worker} msg {m}",
                                    id: $"r{round}-w{worker}-m{m}",
                                    sessionId: created.Id));
                            await Assert.That(appended).IsSuccessful();
                        }
                    });
                }

                await Task.WhenAll(tasks);
                await AssertStorePragmasAsync(store);

                // Handle deactivation: the next physical handle must re-apply all
                // per-connection PRAGMAs through the cache's first-use path.
                SqliteConnection.ClearAllPools();
                await AssertStorePragmasAsync(store);
            }

            // Several store connections alive together each carry the PRAGMAs.
            SqliteConnection[] connections =
            [
                store.OpenConnection(),
                store.OpenConnection(),
                store.OpenConnection(),
                store.OpenConnection(),
            ];
            try
            {
                foreach (SqliteConnection connection in connections)
                {
                    await Assert.That(Scalar(connection, "PRAGMA journal_mode")).IsEqualTo("wal");
                    await Assert.That(Scalar(connection, "PRAGMA synchronous")).IsEqualTo("1");
                    await Assert.That(Scalar(connection, "PRAGMA busy_timeout")).IsEqualTo("5000");
                    await Assert.That(Scalar(connection, "PRAGMA cache_size")).IsEqualTo("-8000");
                    await Assert.That(Scalar(connection, "PRAGMA foreign_keys")).IsEqualTo("1");
                }
            }
            finally
            {
                foreach (SqliteConnection connection in connections)
                {
                    connection.Dispose();
                }
            }

            var read = await store.GetMessagesAsync(created.Id);
            await Assert.That(read).IsSuccessful();
            await Assert.That(read.Value.Count).IsEqualTo(rounds * workers * messagesPerWorker);
        }
        finally
        {
            Cleanup(dbPath);
        }
    }

    [Test]
    public async Task ForeignKeys_AreEnforced_AndConcurrentOperationsKeepPragmas()
    {
        var store = Create(out string dbPath);
        try
        {
            const int sessionCount = 4;
            const int messagesPerSession = 10;
            string[] sessionIds = new string[sessionCount];
            for (int i = 0; i < sessionCount; i++)
            {
                var created = await store.CreateAsync("/proj", "code", "p", "m");
                await Assert.That(created).IsSuccessful();
                sessionIds[i] = created.Value.Id;
            }

            var tasks = new Task[sessionCount];
            for (int s = 0; s < sessionCount; s++)
            {
                int index = s;
                tasks[s] = Task.Run(async () =>
                {
                    for (int m = 0; m < messagesPerSession; m++)
                    {
                        var appended = await store.AppendMessageAsync(
                            sessionIds[index],
                            TestMessages.User($"msg {m}", id: $"m-{index}-{m}", sessionId: sessionIds[index]));
                        await Assert.That(appended).IsSuccessful();
                    }
                });
            }

            await Task.WhenAll(tasks);
            for (int i = 0; i < sessionCount; i++)
            {
                var read = await store.GetMessagesAsync(sessionIds[i]);
                await Assert.That(read).IsSuccessful();
                await Assert.That(read.Value.Count).IsEqualTo(messagesPerSession);
            }

            await AssertStorePragmasAsync(store);

            // The ON DELETE CASCADE foreign key is active on the store's own
            // connection: deleting the session row directly removes its messages.
            using (var conn = store.OpenConnection())
            {
                using var del = conn.CreateCommand();
                del.CommandText = "DELETE FROM sessions WHERE id = @id";
                del.Parameters.AddWithValue("@id", sessionIds[0]);
                await Assert.That(del.ExecuteNonQuery()).IsEqualTo(1);
                using var count = conn.CreateCommand();
                count.CommandText = "SELECT COUNT(*) FROM messages WHERE session_id = @sid";
                count.Parameters.AddWithValue("@sid", sessionIds[0]);
                await Assert.That(count.ExecuteScalar()?.ToString()).IsEqualTo("0");
            }
        }
        finally
        {
            Cleanup(dbPath);
        }
    }
}
