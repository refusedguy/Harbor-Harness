# Harbor.Ipc.Operations

## Overview

Shared daemon-side operation layer for the Harbor IPC client contracts. It owns the
actual session, run, settings, auth and panel-data behavior so the MessagePack
server handlers and `InProcessHarborClient` answer the same requests with the same
`Result` and DTO semantics.

## Layer

Infrastructure (the IPC family).

## Public API

- `HarborDaemonOperations` — constructor takes the core services (`IAgent`,
  `IAgentRegistry`, `ISessionStore`, `IProviderRegistry`) and
  optional daemon services (`IConfigStore`, `AuthStore`, `IProviderHealthCheck`,
  `DiagnosticsAggregator`, `TurnChangeOracle`, `IGitQuery`, `IDirectoryLister`,
  `IFileTreePolicy`, `IDiagnosticsPanel`, `IApprovalCoordinator`).
- Session/run methods: `BindSessionAsync`, `SteerAsync`, `AbortAsync`,
  `ListSessionsPageAsync`, `GetSessionStatsAsync`, `GetSessionTreeAsync`,
  `ForkSessionAsync`, `RewindSessionAsync`, `RetitleSessionAsync`,
  `SearchSessionsAsync`, `GetTranscriptAsync`.
- Settings/auth methods: `GetSettingsAsync`, `UpdateSettingsAsync`,
  `GetAuthStatusAsync`, `SetProviderApiKeyAsync`, `ClearProviderApiKeyAsync`,
  `TestProviderAsync`. Raw keys travel only inbound and are never logged,
  returned or echoed in errors; status responses are masked.
- Panel data: `QueryPanelDataAsync` dispatching `PanelDataKind` to existing
  services and adapters, with stable `UNSUPPORTED` errors for absent optional
  services or unknown kinds.
- `SessionTitleRegenerator` — the shared title regeneration used by both the
  `RetitleSession` operation and the CLI retitle runner.
- `InteractionBroker` — daemon-side approvals/questions broker. It attaches to
  `PermissionService`/`UserQuestionService` as the fallback asker/presenter,
  publishes owner-addressed `InteractionRequested` events through one or more
  subscribed transports, and validates every `ApprovalReply`/`QuestionReply`
  against the exact session, interaction id, invocation id (approvals),
  generation (approvals) and owning client id. Timeout, cancellation, abort,
  owner disconnect and shutdown fail closed (`Deny` / `Unavailable`) once and
  remove the pending entry. A disconnecting owner fails pending interactions
  closed; a reconnecting client can answer only interactions raised after it
  re-acquires the session lease.

## Wiring

`Harbor.Hosting` registers one `HarborDaemonOperations` singleton and one
`InteractionBroker` singleton. The `HarborIpcServer` resolves them from the host
container (falling back to a minimal operations instance when a test host does
not register one; an absent broker leaves interaction replies explicitly
`UNSUPPORTED` and omits the `interactions` handshake capability). The server
attaches the session-lease owner resolver and the broadcaster publisher to the
broker, and connection teardown fails the disconnecting owner's pending
interactions. `InProcessHarborClient` accepts the operations and broker as
optional constructor dependencies; without a broker its interaction replies stay
explicitly fail-closed.

## Usage

```csharp
var operations = new HarborDaemonOperations(
    agent, agents, sessions, providers,
    configStore: configStore,
    authStore: authStore);

Result<SessionPage> page = await operations.ListSessionsPageAsync(
    new SessionListQuery(Limit: 25));
```

## Dependencies

- `Harbor.Ipc.Abstractions` — role DTOs and wire codecs
- `Harbor.Abstractions` — domain service contracts and models
- `Harbor.Application` — diagnostics, turn-change, filesystem and
  `UserQuestionService`
- `Harbor.Permissions` — the concrete `PermissionService` the broker attaches to
- `Harbor.Intelligence` — provider health probe, git query and file-tree policy
- `Harbor.PolicyConfig` — config store, auth store and provider presets
- `Harbor.SessionContext` — session fork service
- `Harbor.Ui.Framework.Abstractions` — diagnostics log ring contract
- Referenced by: `Harbor.Ipc.Server`, `Harbor.Ipc.InProcess` (pinned by `tests/Harbor.Architecture.Tests`)

## Known limitations

- `EnabledSkills` has no persisted field in `HarborConfig`: reads return `null`
  and updates naming it fail with `UNSUPPORTED`.
- `LogsTail` needs an `IDiagnosticsPanel`; a host without one answers
  `UNSUPPORTED`, never an empty/fake log.
- Interaction owner handoff is fail-closed: a disconnect denies/cancels pending
  approvals/questions instead of migrating the live prompt to another connection.
  The reconnecting client can answer only interactions raised after it acquires
  the session lease.
