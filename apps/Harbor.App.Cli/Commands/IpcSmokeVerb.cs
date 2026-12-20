#if HARBOR_WITH_DAEMON
using ConsoleAppFramework;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Env;
using Harbor.Abstractions.Extensions;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Sessions;
using Harbor.App.Cli.Hosting;
using Harbor.Application.Configuration;
using Harbor.Ipc;
using Microsoft.Extensions.DependencyInjection;

namespace Harbor.App.Cli.Commands;

/// <summary>
///     Internal headless IPC smoke: drives a real <see cref="IHarborClient" />
///     over the daemon socket through the operations the published AOT binary
///     must serialize (session enum, message list, agent bind, provider
///     failure, delete). Used by CI and the release workflow only.
/// </summary>
internal static class IpcSmokeVerb
{
    internal static async Task<int> RunAsync(string[] args)
    {
        Ensure.NotNull(args);
        bool registeredProviderOnly = false;
        foreach (string arg in args)
        {
            if (string.Equals(arg, "registered-provider", StringComparison.Ordinal))
            {
                registeredProviderOnly = true;
                continue;
            }

            Console.Error.WriteLine($"ipc-smoke: unexpected argument(s): {string.Join(' ', args)}");
            return 2;
        }

        if (string.IsNullOrEmpty(HarborEnv.Get(HarborEnv.Mode)))
            Environment.SetEnvironmentVariable(HarborEnv.Mode, "ipc-client");

        using var host = HostBuilder.Build([]);
        var client = host.Services.GetRequiredService<IHarborClient>();
        var store = host.Services.GetRequiredService<ISessionStore>();
        return await IpcSmokeRunner.RunAsync(
                Console.Out, Console.Error, client, store, registeredProviderOnly: registeredProviderOnly)
            .ConfigureAwait(false);
    }
}

/// <summary>CAF handler for the internal <c>ipc-smoke</c> verb.</summary>
internal static class CafIpcSmokeCommands
{
    /// <summary>Run the headless IPC round-trip against a running daemon.</summary>
    public static async Task<int> IpcSmoke([Argument] params string[] args) =>
        await IpcSmokeVerb.RunAsync(args).ConfigureAwait(false);
}

/// <summary>
///     Executes the round-trip over a supplied client and local store so the
///     operations are testable without spawning a daemon.
/// </summary>
internal static class IpcSmokeRunner
{
    private const string Agent = "code";
    private const string Provider = "openai";

    internal static async Task<int> RunAsync(
        TextWriter output,
        TextWriter error,
        IHarborClient client,
        ISessionStore localStore,
        CancellationToken ct = default,
        bool registeredProviderOnly = false)
    {
        Ensure.NotNull(output);
        Ensure.NotNull(error);
        Ensure.NotNull(client);
        Ensure.NotNull(localStore);

        try
        {
            await client.ConnectAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Fail(error, "Connect", $"{ex.GetType().Name}: {ex.Message}");
        }

        if (!client.IsConnected)
            return Fail(error, "Connect", "client did not report connected");
        Pass(output, "Connect ok");

        if (registeredProviderOnly)
            return await RunRegisteredProviderBranchAsync(output, error, client, ct).ConfigureAwait(false);

        string model = ProviderPresets.Find(Provider)?.DefaultModel ?? string.Empty;
        Result<Session> created;
        try
        {
            created = await client.CreateSessionAsync(
                Environment.CurrentDirectory, Agent, Provider, model, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Fail(error, "CreateSession", $"{ex.GetType().Name}: {ex.Message}");
        }

        if (created.IsFailure)
            return Fail(error, "CreateSession", created.Error);
        Session session = created.Value;
        if (string.IsNullOrEmpty(session.Id))
            return Fail(error, "CreateSession", "empty session id");
        Pass(output, $"CreateSession ok (id={session.Id}, status={session.Status})");

        // A created session is Idle by design. Persist a non-Idle status in the
        // same HARBOR_HOME the daemon reads so ListSessions round-trips a
        // non-default SessionStatus value through the MessagePack wire.
        Result updated;
        try
        {
            updated = await localStore.UpdateAsync(
                session with { Status = SessionStatus.Working }, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Fail(error, "SeedSessionStatus", $"{ex.GetType().Name}: {ex.Message}");
        }

        if (updated.IsFailure)
            return Fail(error, "SeedSessionStatus", updated.Error);
        Pass(output, "SeedSessionStatus ok (status=Working)");

        Result<IReadOnlyList<Session>> listed;
        try
        {
            listed = await client.ListSessionsAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Fail(error, "ListSessions", $"{ex.GetType().Name}: {ex.Message}");
        }

        if (listed.IsFailure)
            return Fail(error, "ListSessions", listed.Error);
        Maybe<Session> listedSession = listed.Value.TryFirst(s => s.Id == session.Id);
        if (listedSession.HasNoValue)
            return Fail(error, "ListSessions", $"created session {session.Id} missing from list");
        if (listedSession.Value.Status != SessionStatus.Working)
            return Fail(error, "ListSessions",
                $"expected non-Idle status Working, got {listedSession.Value.Status}");
        Pass(output,
            $"ListSessions ok (count={listed.Value.Count}, id={session.Id}, status={listedSession.Value.Status})");

        Result started;
        try
        {
            started = await client.StartAgentAsync(session.Id, Agent, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Fail(error, "StartAgent", $"{ex.GetType().Name}: {ex.Message}");
        }

        if (started.IsFailure)
        {
            if (IsFormatterFailure(started.Error) || !IsExpectedAuthOrProviderFailure(started.Error))
                return Fail(error, "StartAgent", started.Error);
            Pass(output, $"StartAgent expected failure ok ({started.Error})");
        }
        else
        {
            Pass(output, "StartAgent ok (agent=code bound)");

            Result prompt;
            try
            {
                prompt = await client.SendPromptAsync("ipc-smoke no-key probe", ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                return Fail(error, "SendPrompt", $"{ex.GetType().Name}: {ex.Message}");
            }

            if (prompt.IsSuccess)
                return Fail(error, "SendPrompt", "expected missing-key/provider failure but call succeeded");
            if (IsFormatterFailure(prompt.Error) || !IsExpectedAuthOrProviderFailure(prompt.Error))
                return Fail(error, "SendPrompt", prompt.Error);
            Pass(output, $"SendPrompt expected failure ok ({prompt.Error})");
        }

        Result<IReadOnlyList<AgentMessage>> messages;
        try
        {
            messages = await client.GetMessagesAsync(session.Id, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Fail(error, "GetMessages", $"{ex.GetType().Name}: {ex.Message}");
        }

        if (messages.IsFailure)
            return Fail(error, "GetMessages", messages.Error);
        Pass(output, $"GetMessages ok (count={messages.Value.Count})");

        Result deleted;
        try
        {
            deleted = await client.DeleteSessionAsync(session.Id, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Fail(error, "DeleteSession", $"{ex.GetType().Name}: {ex.Message}");
        }

        if (deleted.IsFailure)
            return Fail(error, "DeleteSession", deleted.Error);
        Pass(output, $"DeleteSession ok (id={session.Id})");

        try
        {
            await client.DisconnectAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Fail(error, "Disconnect", $"{ex.GetType().Name}: {ex.Message}");
        }

        Pass(output, "Disconnect ok");
        Pass(output, "all operations passed");
        return 0;
    }

    /// <summary>
    ///     No-network IPC branch that selects a provider the daemon actually
    ///     registered (preferring the always-present local <c>ollama</c>),
    ///     creates a session bound to it and exercises the wire round-trips
    ///     without issuing a prompt or touching the network.
    /// </summary>
    private static async Task<int> RunRegisteredProviderBranchAsync(
        TextWriter output, TextWriter error, IHarborClient client, CancellationToken ct)
    {
        Result<IReadOnlyList<ProviderId>> listed;
        try
        {
            listed = await client.ListProvidersAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Fail(error, "ListProviders", $"{ex.GetType().Name}: {ex.Message}");
        }

        if (listed.IsFailure)
            return Fail(error, "ListProviders", listed.Error);
        IReadOnlyList<ProviderId> providers = listed.Value;
        if (providers.Count == 0)
            return Fail(error, "ListProviders", "no provider is registered");

        string provider = providers[0].Value;
        for (int i = 0; i < providers.Count; i++)
        {
            if (string.Equals(providers[i].Value, "ollama", StringComparison.OrdinalIgnoreCase))
            {
                provider = providers[i].Value;
                break;
            }
        }

        Pass(output, $"RegisteredProviders ok (count={providers.Count}, provider={provider})");

        string model = ProviderPresets.Find(provider)?.DefaultModel ?? string.Empty;
        Result<Session> created;
        try
        {
            created = await client.CreateSessionAsync(
                Environment.CurrentDirectory, Agent, provider, model, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Fail(error, "CreateSession", $"{ex.GetType().Name}: {ex.Message}");
        }

        if (created.IsFailure)
            return Fail(error, "CreateSession", created.Error);
        Session session = created.Value;
        if (string.IsNullOrEmpty(session.Id))
            return Fail(error, "CreateSession", "empty session id");
        Pass(output, $"RegisteredProviderCreateSession ok (id={session.Id}, provider={provider}, status={session.Status})");

        Result started;
        try
        {
            started = await client.StartAgentAsync(session.Id, Agent, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Fail(error, "StartAgent", $"{ex.GetType().Name}: {ex.Message}");
        }

        if (started.IsFailure)
            return Fail(error, "StartAgent", started.Error);
        Pass(output, $"StartAgent ok (agent={Agent}, provider={provider})");

        Result deleted;
        try
        {
            deleted = await client.DeleteSessionAsync(session.Id, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Fail(error, "DeleteSession", $"{ex.GetType().Name}: {ex.Message}");
        }

        if (deleted.IsFailure)
            return Fail(error, "DeleteSession", deleted.Error);
        Pass(output, $"DeleteSession ok (id={session.Id})");

        try
        {
            await client.DisconnectAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Fail(error, "Disconnect", $"{ex.GetType().Name}: {ex.Message}");
        }

        Pass(output, "Disconnect ok");
        Pass(output, "registered provider no-network branch passed");
        return 0;
    }

    private static bool IsFormatterFailure(string message) =>
        message.Contains("FormatterNotRegistered", StringComparison.OrdinalIgnoreCase)
        || message.Contains("GenericEnumFormatter", StringComparison.OrdinalIgnoreCase)
        || message.Contains("MessagePack", StringComparison.OrdinalIgnoreCase)
        || message.Contains("SerializationException", StringComparison.OrdinalIgnoreCase)
        || message.Contains("NotSupportedException", StringComparison.OrdinalIgnoreCase)
        || message.Contains("MissingMethodException", StringComparison.OrdinalIgnoreCase)
        || message.Contains("MissingMemberException", StringComparison.OrdinalIgnoreCase)
        || message.Contains("TypeInitializationException", StringComparison.OrdinalIgnoreCase)
        || message.Contains("InvalidCastException", StringComparison.OrdinalIgnoreCase);

    private static bool IsExpectedAuthOrProviderFailure(string message) =>
        message.Contains("API key", StringComparison.OrdinalIgnoreCase)
        || message.Contains("Auth failed", StringComparison.OrdinalIgnoreCase)
        || message.Contains("credential", StringComparison.OrdinalIgnoreCase)
        || message.Contains("unauthorized", StringComparison.OrdinalIgnoreCase)
        || message.Contains("not found in provider", StringComparison.OrdinalIgnoreCase)
        || (message.Contains("Provider", StringComparison.OrdinalIgnoreCase)
            && message.Contains("not registered", StringComparison.OrdinalIgnoreCase));

    private static int Fail(TextWriter error, string stage, string detail)
    {
        error.WriteLine($"ipc-smoke: FAIL {stage}: {detail}");
        return 1;
    }

    private static void Pass(TextWriter output, string message) =>
        output.WriteLine($"ipc-smoke: {message}");
}
#endif
