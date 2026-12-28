# Harbor.Tui.CellForge.Host

The non-packable TUI adapter host extracted from `Harbor.App.Cli/Repl` by
ADR-088 Phase 4 (H1-H2). It owns the CellForge client loop, frame renderer,
input and click routing, overlay presenters, TUI-only commands and their
adapters. Application state, reducers, effects and the renderer-neutral client
host remain in `Harbor.Ui.App`; the renderer widgets remain in
`Harbor.Tui.CellForge`.

## Layer

**Presentation** - the TUI adapter host row of the CellForge family. It is
non-packable and references only Domain and Presentation assemblies; the CLI
composition root supplies configuration, storage, provider/auth catalogs and
update/diagnostics ports.

## Wiring

`Harbor.App.Cli` references this project from its composition root. The host's
ports are implemented in `apps/Harbor.App.Cli/Repl/CliReplHostPorts.cs`; local
and thin-attach modes share the same `HarborClientHost`, `Registration.AddHarborClient`
composition and role contracts.
