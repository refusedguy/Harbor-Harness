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

## Wiring

`Harbor.Hosting` registers one `HarborDaemonOperations` singleton. The
`HarborIpcServer` resolves it from the host container (falling back to a minimal
instance over the core services when a test host does not register one), and
`InProcessHarborClient` accepts it as an optional constructor dependency with the
same minimal fallback.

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
- `Harbor.Application` — diagnostics, turn-change and filesystem services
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
- Interaction approvals and questions stay fail-closed until the InteractionBroker
  slice wires them.
