# Harbor.Ipc.Server

Hosts the AgentLoop + registries and exposes them via MessagePack RPC over Named Pipe (Windows), Unix Domain Socket (Linux/Mac), or TCP. Used when `HARBOR_MODE=ipc-server`.

## When to use

- **Server mode.** Run as a long-lived background process; UI processes (CLI / Avalonia / WPF / Blazor / MAUI / mobile / web / Python / JS / Rust / Go) connect as clients.
- When the UI is in a different process than the agent loop (e.g. remote TUI over SSH, mobile client talking to a desktop server, web UI talking to a backend).

## When NOT to use

- Single-process apps (use `Harbor.Ipc.InProcess`).
- Apps that need zero-latency agent calls — IPC adds ~1 ms per call.

## Architecture

```
┌────────────────────────────────────────────────────────────┐
│  HarborIpcServer                                          │
│  ┌──────────────────────────────────────────────────────┐  │
│  │  ServerPipeTransport                                 │  │
│  │  (Named Pipe / Unix Domain Socket accept loop)       │  │
│  └──────────────┬───────────────────────────────────────┘  │
│                 │                                          │
│                 ▼                                          │
│  ┌──────────────────────────────────────────────────────┐  │
│  │  MessagePackRpcServer                                │  │
│  │  (per-client task: read frame → dispatch → write)    │  │
│  └──────────────┬───────────────────────────────────────┘  │
│                 │                                          │
│                 ▼                                          │
│  ┌──────────────────────────────────────────────────────┐  │
│  │  RequestDispatcher                                   │  │
│  │  (HarborRequest → HarborResponse via IAgent/Store)   │  │
│  └──────────────┬───────────────────────────────────────┘  │
│                 │                                          │
│                 ▼                                          │
│  ┌──────────────────────────────────────────────────────┐  │
│  │  EventBroadcaster                                    │  │
│  │  (IEventBus subscription → all client streams)       │  │
│  └──────────────────────────────────────────────────────┘  │
└────────────────────────────────────────────────────────────┘
```

## Files

| File                               | Purpose                                                                           |
|------------------------------------|-----------------------------------------------------------------------------------|
| `HarborIpcServer.cs`               | `IHarborServer` impl. Composes transport + dispatcher + broadcaster.              |
| `HarborIpcServerExtensions.cs`     | `UseHarborIpcServer()` DI helper.                                                 |
| `Protocol/RequestDispatcher.cs`    | Dispatches `HarborRequest` → `HarborResponse` via the host's DI services; connection teardown releases leases and fails the owner's pending interactions closed. |
| `Protocol/MessagePackRpcServer.cs` | Per-client request loop; concurrent multi-client.                                 |
| `Protocol/EventBroadcaster.cs`     | Subscribes to `IEventBus`, pushes `HarborEvent`s to all connected client streams. Projection via `AgentEventProjector` (shared with the in-process client, #495); lease routing reads the projector's state, it never writes it. Also publishes owner-addressed `InteractionRequested` envelopes through `PublishInteractionAsync`. |
| `Protocol/RequestHandlers.cs`      | Request handlers, including `RespondApprovalRequestHandler` and `RespondQuestionRequestHandler` through `InteractionBroker`, and the handshake capability that advertises `interactions` only when a broker is wired. |
| `Protocol/ResilientFrameReader.cs` | Fault-tolerant frame reading across flaky connections.                            |
| `Protocol/SessionLeaseRegistry.cs` | Session ownership tracking for multi-client access.                               |
| `Transport/ServerPipeTransport.cs` | Named Pipe (Windows) / Unix Domain Socket (Linux/Mac) accept loop.                |
| `Transport/TcpServerTransport.cs`  | TCP accept loop for cross-host clients.                                           |

## Interactions

When the container registers an `InteractionBroker`, the server resolves it once,
attaches the `SessionLeaseRegistry` owner resolver and its `EventBroadcaster`
publisher, routes `InteractionRequested` only to the client that owns the
session lease, and serves `RespondApprovalRequest` / `RespondQuestionRequest`
through the broker. Replies from any other client or with a stale identity
return the typed `stale` outcome and never touch the pending interaction. Owner
disconnect fails that owner's pending interactions closed (approval `Deny`,
question `Unavailable`); server stop fails every pending interaction closed. A
host without a broker keeps the reply handlers explicitly `UNSUPPORTED` and
omits the `interactions` handshake capability.

## Registration

```csharp
// In your composition root (Program.cs):
services.UseHarborIpcServer(pipeName: "harbor-ipc");

// Then in your app startup:
var server = host.Services.GetRequiredService<IHarborServer>();
await server.StartAsync();
// ... run until shutdown ...
await server.StopAsync();
```

## Thread safety

- Multiple clients can connect concurrently — each gets its own dedicated `Task`.
- Writes to each client stream are serialized through a per-stream `SemaphoreSlim`.
- The `EventBroadcaster` snapshots the client list under a `Lock` before each broadcast.
- One dead client (broken pipe) never blocks the others — failures are isolated and the dead client is removed.
- `EventBroadcaster.UnmappedEventCount` stays 0: a bus event type the shared projector does not know is logged at Error and counted, never dropped silently (#495).

## See also

- `Harbor.Ipc.Abstractions/README.md` — protocol contract.
- `Harbor.Ipc.Client/README.md` — remote client.
