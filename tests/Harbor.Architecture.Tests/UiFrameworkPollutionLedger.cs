namespace Harbor.Architecture.Tests;

/// <summary>One frozen Harbor-specific file and the exact top-level types it declares.</summary>
internal sealed record UiFrameworkDebtRow(string File, string[] Types, string Reason);

/// <summary>
///     Shrink-only ledger of Harbor-specific code still living in <c>src/Harbor.Ui.Framework*</c>.
///     Frozen from the tree on 2026-12-27 for ADR-088 Phase 0; rows may only be removed as the
///     migration moves or deletes the types. New Harbor-specific code fails the guard instead.
/// </summary>
internal static class UiFrameworkPollutionLedger
{
    internal static readonly UiFrameworkDebtRow[] Rows =
    [
        new("src/Harbor.Ui.Framework.Abstractions/Diagnostics/LogRow.cs", ["LogRow", "LogRowFormat"], "Generic log row still calls Harbor.Abstractions.Extensions.Ensure; drop the Domain-assembly helper edge (ADR-088 F7)."),
        new("src/Harbor.Ui.Framework.Abstractions/ToolCallState.cs", ["ToolCallState", "ToolCallStateExtensions"], "Harbor tool-call lifecycle vocabulary; kept in generic contracts for F1 and deferred to a later ADR-088 state slice."),
        new("src/Harbor.Ui.Framework.Rendering/UnicodeWidth.cs", ["UnicodeWidth"], "Generic display-width helper still calls Harbor.Abstractions.Extensions; move helper to Harbor.Extensions and drop the Domain edge (ADR-088 F6)."),
        new("src/Harbor.Ui.Framework.Rendering/Widgets/ApprovalGateView.cs", ["ApprovalChoice", "ApprovalGateView"], "Harbor chat-status, approval or question cell widget; moves into the CellForge primitive/widget layer (ADR-088 F6)."),
        new("src/Harbor.Ui.Framework.Rendering/Widgets/MascotPhases.cs", ["AgentPhase", "MascotReaction"], "Harbor agent and mascot phase vocabulary; moves into the CellForge primitive/widget layer (ADR-088 F6)."),
        new("src/Harbor.Ui.Framework.Rendering/Widgets/QuestionFormState.cs", ["QuestionAnswerState", "QuestionFormState"], "Harbor question-form state; moves to Harbor.Ui.App state (ADR-088 F5b/F6)."),
        new("src/Harbor.Ui.Framework.Rendering/Widgets/QuestionFormView.cs", ["QuestionOption", "QuestionItem", "QuestionAnswer", "QuestionFormView"], "Harbor chat-status, approval or question cell widget; moves into the CellForge primitive/widget layer (ADR-088 F6)."),
        new("src/Harbor.Ui.Framework.Rendering/Widgets/StatusViewModel.cs", ["StatusViewModel", "StatusBarWidget"], "Harbor chat-status, approval or question cell widget; moves into the CellForge primitive/widget layer (ADR-088 F6)."),
        new("src/Harbor.Ui.Framework.Services/Services/IDispatcherAdapter.cs", ["IDispatcherAdapter"], "Generic UI-thread dispatcher seam consumed by Harbor.Ui.Framework.ViewModels.StoreSubscriberViewModel; flagged only because its Bind/UiState surface names the pre-generic UiStore, which ADR-088 F5a rewrites without moving this contract into Harbor.Ui.App."),
        new("src/Harbor.Ui.Framework.State/Agent/AgentReducer.cs", ["AgentReducer"], "Harbor agent-event reducer; moves to Harbor.Ui.App state (ADR-088 F5b)."),
        new("src/Harbor.Ui.Framework.State/ChatDomainState.cs", ["ChatDomainState"], "Harbor chat and session domain state; becomes the Chat slice of HarborUiState (ADR-088 F5b)."),
        new("src/Harbor.Ui.Framework.State/Diff/DiffPreview.cs", ["DiffPayload", "DiffPreview"], "Harbor diff-preview payload; moves to Harbor.Ui.App state (ADR-088 F5b)."),
        new("src/Harbor.Ui.Framework.State/Diff/DiffPreviewJsonContext.cs", ["DiffPreviewJsonContext"], "Harbor diff-preview payload; moves to Harbor.Ui.App state (ADR-088 F5b)."),
        new("src/Harbor.Ui.Framework.State/Markup/MarkupAnnotationModel.cs", ["MarkupKind", "NormalizedPoint", "MarkupAnnotation", "MarkupUndoFrame", "MarkupAnnotationModel"], "Harbor markup overlay state and reducer; moves to Harbor.Ui.App state (ADR-088 F5b)."),
        new("src/Harbor.Ui.Framework.State/Markup/MarkupOverlayState.cs", ["MarkupDraft", "MarkupOverlayState"], "Harbor markup overlay state and reducer; moves to Harbor.Ui.App state (ADR-088 F5b)."),
        new("src/Harbor.Ui.Framework.State/Markup/MarkupReducer.cs", ["MarkupReducer"], "Harbor markup overlay state and reducer; moves to Harbor.Ui.App state (ADR-088 F5b)."),
        new("src/Harbor.Ui.Framework.State/Markup/MarkupSendPreamble.cs", ["MarkupSendPreamble"], "Harbor markup overlay state and reducer; moves to Harbor.Ui.App state (ADR-088 F5b)."),
        new("src/Harbor.Ui.Framework.State/Panels/IFileTreeLoader.cs", ["IFileTreeLoader"], "Harbor panel provider or panel-layout contract; moves to Harbor.Ui.App.Panels and generic layout (ADR-088 F5c/F5d)."),
        new("src/Harbor.Ui.Framework.State/Panels/IPanelProvider.cs", ["IPanelProvider"], "Harbor panel provider or panel-layout contract; moves to Harbor.Ui.App.Panels and generic layout (ADR-088 F5c/F5d)."),
        new("src/Harbor.Ui.Framework.State/Panels/IPanelRegistry.cs", ["PanelRegistryView", "PanelRegistry", "IPanelRegistry", "PanelRegistryLog"], "Harbor panel provider or panel-layout contract; moves to Harbor.Ui.App.Panels and generic layout (ADR-088 F5c/F5d)."),
        new("src/Harbor.Ui.Framework.State/Panels/IPanelSessionGateway.cs", ["IPanelSessionGateway"], "Harbor panel provider or panel-layout contract; moves to Harbor.Ui.App.Panels and generic layout (ADR-088 F5c/F5d)."),
        new("src/Harbor.Ui.Framework.State/Panels/ITuiPanelPlugin.cs", ["ITuiPanelPlugin"], "Harbor panel provider or panel-layout contract; moves to Harbor.Ui.App.Panels and generic layout (ADR-088 F5c/F5d)."),
        new("src/Harbor.Ui.Framework.State/Panels/PanelContext.cs", ["PanelContext"], "Harbor panel provider or panel-layout contract; moves to Harbor.Ui.App.Panels and generic layout (ADR-088 F5c/F5d)."),
        new("src/Harbor.Ui.Framework.State/Panels/PanelServices.cs", ["PanelServices"], "Harbor panel provider or panel-layout contract; moves to Harbor.Ui.App.Panels and generic layout (ADR-088 F5c/F5d)."),
        new("src/Harbor.Ui.Framework.State/Panels/TuiPanel.cs", ["TuiPanelPlacement", "TuiPanelState", "TuiPanel"], "Harbor panel provider or panel-layout contract; moves to Harbor.Ui.App.Panels and generic layout (ADR-088 F5c/F5d)."),
        new("src/Harbor.Ui.Framework.State/Session/SessionReducer.cs", ["SessionReducer"], "Harbor session state or reducer; moves to Harbor.Ui.App state (ADR-088 F5b)."),
        new("src/Harbor.Ui.Framework.State/SessionInfo.cs", ["SessionInfo"], "Harbor session state or reducer; moves to Harbor.Ui.App state (ADR-088 F5b)."),
        new("src/Harbor.Ui.Framework.State/Slots/QuickSwitchSlots.cs", ["QuickSwitchSlots"], "Harbor quick-switch session slots; moves to Harbor.Ui.App state (ADR-088 F5b)."),
        new("src/Harbor.Ui.Framework.State/State/AppMsg.cs", ["AppMsg"], "Non-generic Harbor AppMsg/AppReducer composition; split into generic reducer and Harbor UI app store (ADR-088 F5a/F5b)."),
        new("src/Harbor.Ui.Framework.State/State/AppReducer.cs", ["ReduceResult", "IAppReducerPlugin", "AppReducer"], "Non-generic Harbor AppMsg/AppReducer composition; split into generic reducer and Harbor UI app store (ADR-088 F5a/F5b)."),
        new("src/Harbor.Ui.Framework.State/State/AsyncDataBinder.cs", ["AsyncDataBinder", "IAsyncDataSink"], "Generic async binder still calls Harbor.Abstractions.Extensions.Ensure; drop the Domain-assembly helper edge (ADR-088 F5a)."),
        new("src/Harbor.Ui.Framework.State/State/ChatAction.cs", ["ChatAction", "FocusMode", "ChatCommands"], "Harbor chat, workspace, tool, key-map or effect-host state; moves to Harbor.Ui.App state (ADR-088 F5b)."),
        new("src/Harbor.Ui.Framework.State/State/ChatAppMsg.cs", ["ChatAppMsg"], "Harbor chat, workspace, tool, key-map or effect-host state; moves to Harbor.Ui.App state (ADR-088 F5b)."),
        new("src/Harbor.Ui.Framework.State/State/ChatAppReducer.cs", ["ChatAppReducer", "ChatAppReducerPlugin"], "Harbor chat, workspace, tool, key-map or effect-host state; moves to Harbor.Ui.App state (ADR-088 F5b)."),
        new("src/Harbor.Ui.Framework.State/State/ChatKeyMap.cs", ["ChatKeyMap"], "Harbor chat, workspace, tool, key-map or effect-host state; moves to Harbor.Ui.App state (ADR-088 F5b)."),
        new("src/Harbor.Ui.Framework.State/State/EnterKeyPolicy.cs", ["EnterKeyPolicy"], "Harbor chat, workspace, tool, key-map or effect-host state; moves to Harbor.Ui.App state (ADR-088 F5b)."),
        new("src/Harbor.Ui.Framework.State/State/FileTreeSnapshot.cs", ["FileTreeEntry", "FileTreeSnapshot"], "Harbor chat, workspace, tool, key-map or effect-host state; moves to Harbor.Ui.App state (ADR-088 F5b)."),
        new("src/Harbor.Ui.Framework.State/State/InputModel.cs", ["InputModel", "InputMsg"], "Generic input model still carries slash-command autocomplete vocabulary; genericize before moving chat vocabulary (ADR-088 F5a)."),
        new("src/Harbor.Ui.Framework.State/State/KeyActionRegistry.cs", ["KeyActionRegistry"], "Harbor chat, workspace, tool, key-map or effect-host state; moves to Harbor.Ui.App state (ADR-088 F5b)."),
        new("src/Harbor.Ui.Framework.State/State/KeyEventAdapter.cs", ["KeyEventAdapter"], "Harbor chat, workspace, tool, key-map or effect-host state; moves to Harbor.Ui.App state (ADR-088 F5b)."),
        new("src/Harbor.Ui.Framework.State/State/PrCommentCard.cs", ["PrCommentCard"], "Harbor chat, workspace, tool, key-map or effect-host state; moves to Harbor.Ui.App state (ADR-088 F5b)."),
        new("src/Harbor.Ui.Framework.State/State/ShellStatus.cs", ["ShellStatus"], "Harbor chat, workspace, tool, key-map or effect-host state; moves to Harbor.Ui.App state (ADR-088 F5b)."),
        new("src/Harbor.Ui.Framework.State/State/StatusBarText.cs", ["StatusBarText"], "Harbor chat, workspace, tool, key-map or effect-host state; moves to Harbor.Ui.App state (ADR-088 F5b)."),
        new("src/Harbor.Ui.Framework.State/State/ToolCallSnapshot.cs", ["ToolCallSnapshot"], "Harbor chat, workspace, tool, key-map or effect-host state; moves to Harbor.Ui.App state (ADR-088 F5b)."),
        new("src/Harbor.Ui.Framework.State/State/TuiEffectHost.cs", ["ITuiEffectHandler", "TuiEffectHandlerRegistry", "TuiEffectHost", "TuiEffectHostLog"], "Harbor chat, workspace, tool, key-map or effect-host state; moves to Harbor.Ui.App state (ADR-088 F5b)."),
        new("src/Harbor.Ui.Framework.State/State/UiState.cs", ["ActiveMessage", "CostSnapshot", "UiState"], "Non-generic Harbor UiState or UiStore; replaced by generic FrameworkUiState/UiStore plus HarborUiState/HarborUiStore (ADR-088 F5a/F5b)."),
        new("src/Harbor.Ui.Framework.State/State/UiStore.cs", ["TuiEffect", "ITuiEffectRunner", "UiStore", "UiStateChangedEventArgs"], "Non-generic Harbor UiState or UiStore; replaced by generic FrameworkUiState/UiStore plus HarborUiState/HarborUiStore (ADR-088 F5a/F5b)."),
        new("src/Harbor.Ui.Framework.State/Tabs/ClosedTab.cs", ["ClosedTab"], "Harbor session tab-strip state or reducer; moves to Harbor.Ui.App state (ADR-088 F5b)."),
        new("src/Harbor.Ui.Framework.State/Tabs/SessionTab.cs", ["SessionTab"], "Harbor session tab-strip state or reducer; moves to Harbor.Ui.App state (ADR-088 F5b)."),
        new("src/Harbor.Ui.Framework.State/Tabs/TabStripReducer.cs", ["TabStripReducer"], "Harbor session tab-strip state or reducer; moves to Harbor.Ui.App state (ADR-088 F5b)."),
        new("src/Harbor.Ui.Framework.State/Tabs/TabStripSnapshot.cs", ["TabStripSnapshot"], "Harbor session tab-strip state or reducer; moves to Harbor.Ui.App state (ADR-088 F5b)."),
        new("src/Harbor.Ui.Framework.State/Tabs/TabStripState.cs", ["TabStripState"], "Harbor session tab-strip state or reducer; moves to Harbor.Ui.App state (ADR-088 F5b)."),
        new("src/Harbor.Ui.Framework.State/TerminalUiState.cs", ["TerminalUiState"], "Mixed terminal state holding Harbor file-tree, PR and panel fields; split into FrameworkUiState and Harbor workspace slice (ADR-088 F5d)."),
        new("src/Harbor.Ui.Framework.State/ToolCallKey.cs", ["ToolCallKey"], "Harbor chat, workspace, tool, key-map or effect-host state; moves to Harbor.Ui.App state (ADR-088 F5b)."),
        new("src/Harbor.Ui.Framework.ViewModels/Animation/CostAnimator.cs", ["CostAnimator"], "Harbor chat, session, status or tool view-model; moves to Harbor.Ui.App view-models and genericizes the base (ADR-088 F4)."),
        new("src/Harbor.Ui.Framework.ViewModels/Converters/StatusMappers.cs", ["StatusMappers"], "Harbor chat, session, status or tool view-model; moves to Harbor.Ui.App view-models and genericizes the base (ADR-088 F4)."),
        new("src/Harbor.Ui.Framework.ViewModels/ViewModels/ChatLineViewModel.cs", ["ChatLineViewModel"], "Harbor chat, session, status or tool view-model; moves to Harbor.Ui.App view-models and genericizes the base (ADR-088 F4)."),
        new("src/Harbor.Ui.Framework.ViewModels/ViewModels/ChatViewModelBase.cs", ["ChatViewModelBase"], "Harbor chat, session, status or tool view-model; moves to Harbor.Ui.App view-models and genericizes the base (ADR-088 F4)."),
        new("src/Harbor.Ui.Framework.ViewModels/ViewModels/DiffViewModelBase.cs", ["DiffViewModelBase"], "Harbor chat, session, status or tool view-model; moves to Harbor.Ui.App view-models and genericizes the base (ADR-088 F4)."),
        new("src/Harbor.Ui.Framework.ViewModels/ViewModels/SessionItemViewModel.cs", ["SessionItemViewModel"], "Harbor chat, session, status or tool view-model; moves to Harbor.Ui.App view-models and genericizes the base (ADR-088 F4)."),
        new("src/Harbor.Ui.Framework.ViewModels/ViewModels/StoreSubscriberViewModel.cs", ["StoreSubscriberViewModel"], "Harbor chat, session, status or tool view-model; moves to Harbor.Ui.App view-models and genericizes the base (ADR-088 F4)."),
        new("src/Harbor.Ui.Framework.ViewModels/ViewModels/TokenUsageViewModel.cs", ["TokenUsageViewModel", "TokenUsageBarViewModel"], "Harbor chat, session, status or tool view-model; moves to Harbor.Ui.App view-models and genericizes the base (ADR-088 F4)."),
        new("src/Harbor.Ui.Framework.ViewModels/ViewModels/ToolCallProjection.cs", ["ToolCallProjection"], "Harbor chat, session, status or tool view-model; moves to Harbor.Ui.App view-models and genericizes the base (ADR-088 F4)."),
        new("src/Harbor.Ui.Framework.ViewModels/ViewModels/ToolCallViewModel.cs", ["ToolCallViewModel"], "Harbor chat, session, status or tool view-model; moves to Harbor.Ui.App view-models and genericizes the base (ADR-088 F4)."),
    ];
}
