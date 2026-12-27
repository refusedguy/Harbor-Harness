# UiScreenModel — Screen Model Specification

## Overview

`UiScreenModel` is the framework-agnostic projection of `HarborUiState` into a form that
each renderer can consume. It is produced by `IUiProjector.Project(HarborUiState, long revision = 0)` — a pure
function with no I/O, no dispatcher, no framework references; the caller passes
the store revision so the stale-drop guard and fingerprint keep store ordering.

## Assembly

`Harbor.Ui.App.Projection` (in `src/Harbor.Ui.App/Projection/`)

## Threading contract

1. `IUiProjector.Project` — pure, thread-safe, no dispatcher.
2. `UiStore<TState, TMsg, TEffect>` notifications — consume `e.State` and the
   store-owned monotonic `e.Revision` (`UiStoreChangedEventArgs<TState>`); never
   re-read `store.State` in the handler, and drop any notification with
   `Revision <= last applied` (`IsStale`) — CAS success and delivery are not
   atomic across threads, so late notifications must not rewind state.
3. `IUiViewport.Apply` — either called already on the UI/main loop thread, or
   marshals itself and reads `store.State` inside the callback (latest-wins).

## Identity contract

- Each `UiBlock.Id` is stable across stream updates.
- Message: `msg:{index}`; tool: the `ToolCallId` when present (see `ToolCallKey`),
  else `tool:{lineIndex}` / `tool-result:{lineIndex}`; panel: `panel:{name}`.
- Adapters reconcile by Id (GUI) or full-repaint (TUI).

## Streaming contract

- On delta: same block Id, `Phase=Streaming`, updated Spans.
- Coalescing: if apply does not keep up, intermediate screens drop (latest wins).
- `Transcript.StreamingBlockId` points to the block that is currently streaming.

## Panel contract

- Visibility, pinned, size, body — all in `UiSidePanelModel`.
- Invariant: `IsVisible=true` ⇒ adapter MUST mount panel in layout tree.
- Invariant: `IsVisible=false` ⇒ MUST unmount or set Collapsed (uniform policy).

## Tool card contract

- In state: explicit `ToolCallId` on call and result lines.
- In model: one `ToolCallCardModel` with `Status = Pending | Running | Done | Error`.
- Forbidden: view looks for "next line as result" by index.

## CellForge store adapter and primitive composition (ADR-088 F6)

CellForge owns the TUI store adapter and screen composition, not the generic
rendering package:

- `Harbor.Tui.CellForge` declares `IProjector<in TState>` and
  `ScreenProjectorRegistry` (`Chat/Projection/ScreenProjectors.cs`). The chat
  projector is `ChatScreenProjector : IProjector<UiState>`; the neutral screen
  projector is `GenericScreenProjector : IProjector<UiState>`.
- `CellForgeViewport : IUiViewport` (`Chat/Adapters/CellForgeViewport.cs`)
  consumes the projected `UiScreenModel` without copying its lines.
- The Harbor cell widgets live in `Harbor.Tui.CellForge/Widgets` under
  `Harbor.Tui.CellForge.Widgets`: `StatusViewModel`/`StatusBarWidget`,
  `MascotPhases` (`AgentPhase`, `MascotReaction`), `ApprovalGateView` and
  `QuestionFormView`. They receive plain view data or immutable snapshots
  (`QuestionFormState`) plus semantic callbacks, paint through the generic
  `Harbor.Ui.Framework.Rendering` primitives (`ScreenBuffer`, `Rect`, `IChatBlock`,
  `IFocusTarget`, `StatusBarLayout`), and never read the store, projection, IPC
  or daemon directly.
- `CellForgeWidgetLayerRules` and `CellWidgetLayerCompositionTests` pin the
  boundary and the composition contract.

## Fields

### UiHeaderModel
- `Model`, `Provider`, `AgentName` — session chrome
- `IsAgentRunning`, `IsStreaming` — activity flags
- `Cost` — token/cost accounting

### UiTranscriptModel
- `Blocks` — list of `UiBlock` (message, separator, system notice)
- `StickToBottomVersion` — scroll policy hint (null = no auto-scroll)
- `StreamingBlockId` — id of the block currently receiving delta text

### UiBlock (abstract)
- `Id` — stable identifier

### UiMessageBlock
- `Id`, `Role`, `Spans`, `Phase` (Complete/Streaming/Thinking), `ToolCall`

### UiSeparatorBlock
- `Id`

### UiSystemNoticeBlock
- `Id`, `Text`, `Style`

### StyledSpan
- `Text`, `Foreground`, `Background`, `Bold`, `Italic`, `Underline`, `Dim`
- No framework-specific markup strings — only structured data.

### ToolCallCardModel
- `ToolCallId`, `ToolName`, `ArgsPreview`, `Status`, `ResultPreview`

### UiSidePanelModel
- `Id`, `Title`, `IsVisible`, `IsPinned`, `Size`, `Body`

### UiInputModel
- `Text`, `Caret`, `IsEnabled`, `Placeholder`, `Mode`

### UiStatusBarModel
- `Segments` — ordered list of text segments with alignment and style

### UiFocusTarget
- `Kind` (Chat/Input/Panel/Modal), `PanelId` (nullable)

### UiThemeModel
- `Name`, `SemanticTokens` (map of semantic role → color token)

### UiScreenModel (root)
- `Header`, `Transcript`, `StatusBar`, `Input`, `SidePanels`, `Focus`, `Theme`, `StateRevision`
