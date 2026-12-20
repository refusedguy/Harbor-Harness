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
