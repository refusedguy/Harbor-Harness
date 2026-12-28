# Harbor.Tui.CellForge

Следующее поколение терминального рендера Harbor: собственный входной пайплайн
(kitty / SGR-mouse / bracketed paste), клеточный cell-diff рендер и виджеты
живого чата. BCL-only, AOT-совместимо, 0 unsafe. **Движок (alt-screen/inline
рендер, ввод, стриминг) — рабочий и включён в интерактивный REPL как
полноценный бэкенд; интеграция с `Harbor.Ui.Framework` (проекция, TEA-цикл,
панели, сессии) — в процессе, см. [docs/ROADMAP.md §Completed — ConsoleEx MVP](../../docs/ROADMAP.md#-completed--consoleex-mvp-ce-0ce-5).**

> Историческое имя проекта — `Harbor.Tui.ConsoleEx` (MVP CE-0…CE-4). Канонический
> id бэкенда — `cellforge`, `consoleex` остался legacy-алиасом (принимается везде,
> где выбирается рендер). Раньше рядом жил отдельный ADDITIVE-бэкенд
> `Harbor.Tui.NickConsoleEx` (`HARBOR_TUI=nickconsoleex`) поверх
> nickprotop/ConsoleEx (SharpConsoleUI). Он убран из продукта и переехал в
> `contrib/` (ADR-019), так что `nickconsoleex` больше ничего не выбирает.

## Как включить

CellForge — opt-in, legacy-рендеры не затронуты. Три способа (по убыванию приоритета):

```bash
# 1) Переменная окружения (consoleex — legacy-алиас того же бэкенда)
HARBOR_TUI=cellforge dotnet run --project apps/Harbor.App.Cli

# 2) config.json (~/.harbor/config.json)
{ "tui": "cellforge" }

# 3) cli.json (~/.harbor/cli.json)
{ "defaultTuiRenderer": "cellforge" }
```

Kill-switch в `~/.harbor/config.json` (приоритет выше выбора рендера).
Имя JSON-секции историческое (`consoleEx`) — так её читает
`Harbor.Application/Configuration` (`CellForgeUiConfig`), переименованию не подлежит
без миграции конфигов:

```jsonc
{
  "tui": "cellforge",
  "ui": {
    "consoleEx": {
      "enabled": true,      // false ⇒ откат на legacy ANSI с предупреждением в логе
      "syncUpdates": true   // DECSYNC CSI ?2026 h/l вокруг кадра
    }
  }
}
```

Секция пишется в config.json только при отклонении от дефолтов. Устаревшая
корневая форма `{ "consoleEx": { … } }` (CE-4 промежуточные сборки) всё ещё
читается, но больше не записывается.

## Known limitations


- onboarding-мастер (`/setup`) требует legacy-рендер; если он не завершён,
  CellForge откладывается до следующего запуска;
- `/setup` внутри CellForge печатает подсказку вместо интерактивного ввода;
- Windows: `HARBOR_TUI=cellforge` использует `WindowsVtModeController`
  по умолчанию (issue #1249, bring-up slice 2: Win32 Console API —
  `SetConsoleMode` + `VIRTUAL_TERMINAL_INPUT`/`VIRTUAL_TERMINAL_PROCESSING`,
  CP 65001 + UTF-8). Откат на legacy остаётся только capability-откатом:
  raw-mode проба не удалась (перенаправленный stdin, консоль отказала
  `SetConsoleMode`) — отказ пишется в лог, не в молчаливый фолбэк.
  `HARBOR_CELLFORGE_WINDOWS=0` — явный opt-out на legacy (до slice 2 эта
  переменная была opt-in: `=1` включал bring-up);
- kitty-протокол не пушится (консервативный legacy-энкодинг); Shift+Enter /
  Ctrl-комбинации, неразличимые без kitty, деградируют явно.

## Что запускается

Движок терминала ввода-вывода живёт в `Harbor.Tui.CellForge.Engine/` (подробно —
его [README](../Harbor.Tui.CellForge.Engine/README.md)); чат-слой — в `Chat/`
этого проекта. Неймспейсы остались `Harbor.Tui.CellForge.*` (сплит — issue #33).

| Подсистема | Файлы | Ответственность |
|---|---|---|
| Capabilities | `Engine/Capabilities/` (7: `TerminalCapabilities`, `CapabilityProber`, `TerminalQueries`, `TerminalBackgroundProbe`, `InlineImageProbe`, `NotifyProbe`, `RgbColor`) | проба возможностей терминала: цвета, фон, inline-картинки (kitty/Sixel/OSC1337), уведомления (OSC99/OSC777) |
| Input | `Engine/Input/` (21: `TerminalInputSource(+Options)`, `TerminalInputStream`, `InputEvent`, `KeyEvent(+Type/Code/Modifiers)`, `MouseEvent`/`MouseRouter`, `PasteEvent`/`PasteSanitizer`, `ResizeSignal`, `FocusRouter`/`IFocusTarget`, `CapabilityEvent`, `UiKeyDto`, `ITerminalModeController`/`Null`/`UnixTermios`/`WindowsVt`) | поток чтения stdin → типизированные события (key/mouse/paste/resize); raw-mode контроллеры; bracketed-paste anti-injection |
| Parsing | `Engine/Parsing/` (4: `EscapeSequenceParser`, `ParserOptions`, `ParserState`, `Utf8IncrementalDecoder`) | байтовый state-machine парсер: kitty-клавиатура, SGR-мышь, bracketed paste, инкрементальный UTF-8 |
| Rendering | `Engine/Rendering/` (27: `AnsiWriter` (SGR-автомат), `DiffEngine`/`FrameDiff`, `ScreenBuffer`/`BufferSwapChain`, `Cell`/`CellStyle`/`UnicodeWidth`, `LayoutPrimitives`+`ContainerNode`/`FlexLayout`/`ZStackNode`/`DirtyRect`, `ITerminalBackend`/`ISyncTerminalBackend`/`StdoutBackend`, `Osc99Notify`/`Osc777Notify`/`Osc52Clipboard`/`Osc1337Image`+`InlineImageEncoder`, `Graphics`, `PostFx`, `SpringFx`, `EngineStageCounters`) | BACK/FRONT буферы, один атомарный флаш на кадр; layout-дерево; OSC-форматтеры |
| Widgets (verbatim batch A + adapted batch B) | `Engine/Widgets/` (10: `SpinnerStrip`, `RetryCountdown`, `JpegProbe`, `ScrollableViewport`+`ScrollInfo`, `MascotMode`, `ToolOutputCollapse`, `ThinkingSummary`, `FuzzyMatcher`, `AutocompletePalette`, `AutocompleteMode`), `Engine/Streaming/` (1: `CommitTickPacer`) | #1620 (batch A): чистые BCL-листья дословно; #1627 (batch B): адаптированные — guard-retype `Ensure.NotNull` → `ArgumentNullException.ThrowIfNull`, `AutocompleteMode` переехал из `AutocompleteTrigger.cs` |
| Streaming | `Chat/Streaming/` (16: `ScreenSession`, `ChatScreenBridge`, `ChatScreenBridge` visitors `AgentEventVisitor`+`AgentEventDispatcher`+`BridgeLlmEventVisitor`+`HistoryVisitor`, `HistoryReplay`, `InlineImageAdapter`, `InlineAgentStreamBridge`, `StreamBlock`, `StreamCoalescer`, `MarkdownStreamBuffer`, `ApprovalGateRouter` (thin adapter over `Harbor.Ui.App.Dialogs.ApprovalGateController`), `ContextSegmentSync`, `EventSubscription`, `ToolCardTracker`) | события агента → блоки ленты (стрим pacing — `CommitTickPacer`, переехал в Engine #1620); alt-screen и inline пути. ADR-088 S14: tool/task/read-group/sub-agent state (`ToolCardStream`, `TaskCardState`, `ReadGroupState`, `ToolCallCardState`, `ToolArgsShaper`, `ToolDiffExtractor`, `SubAgentCardTracker`, `SubAgentEventFeed`, `AgentEventAdaptationState`, `StreamingController`) живёт в `Harbor.Ui.App/Streaming`; TUI-адаптер держит только timeline-блоки, клоки, dirty/paint/hit и image/kitty hand-off |
| Chat-слой | `Chat/Rendering/` (`ComposerController` TUI-адаптер без состояния, `PromptRenderer`/`PromptViewport` paint/wrap, `VimComposerMode` key router, `InlineSession`, `LayoutTree`, …), `Chat/Panels/` (`CellForgePanelAdapter`: paint/key adapter only; builtin providers, rows, metadata, decoders and panel state live in `Harbor.Ui.App/Panels`), `Chat/Adapters/` (2), `Chat/Projection/` (`ScreenProjectors`, `SideBarProjection`+`SideBarProjectionCache`) | композер и его саб-режимы; панели; адаптеры; онбординг; проекция состояния в виджеты. ADR-088 S7: состояние композера/промпта (`ComposerUiState`, `PromptBuffer`, `PromptHistoryState`, `DictationUiState`, очередь, vim flags, `PromptSubmitPolicy`, `SessionPromptHistoryController`) живёт в `Harbor.Ui.App/Composer` |
| Harbor cell widgets | `Widgets/` (4: `StatusViewModel`+`StatusBarWidget`, `MascotPhases` (`AgentPhase`/`MascotReaction`), `ApprovalGateView`+`ApprovalGateComponent`, `QuestionFormView`+`QuestionFormComponent`), namespace `Harbor.Tui.CellForge.Widgets` | ADR-088 F6/S8: moved out of generic `Harbor.Ui.Framework.Rendering` into the CellForge primitive/widget layer; paint/hit/key adapters over `Harbor.Ui.App.State` snapshots (`ApprovalGateState`/`ApprovalChoice`/`QuestionFormState`) and semantic callbacks over generic Rendering primitives; `ApprovalGateView` is the cell-DX pilot; `QuestionFormView`, `SetupChecklistOverlay` and `CompactionPillBlock` paint cached cell layouts |
| Cell DX | `Layout/` (4: `CellLayout`, `CellCard`+`CellCanvas`, `CellComponent`, `KeyBindings`), namespace `Harbor.Tui.CellForge.Layout` | Renderer-side cell component layer over `ScreenBuffer`/Rendering primitives: one cached layout per props/width owns fills, spans, rails, hit regions with semantic actions, skip-row viewport paint, optional style-role override and ordered custom paint (custom hooks interleave with spans/rails in build order); typed key bindings derive hint rows; no domain state |
| Widgets | `Chat/Widgets/` (`VirtualizedChatTimeline`, `ChatScreen`+`ChatShellLayout`, `ShellSidebarView`+`ShellSidebarLayout`+`ShellSidebarComponent`+`ShellSidebarDisplayMode` (thin paint/hit adapter over cached per-mode cell layouts with action hit regions; shell state, row models and projections live in `Harbor.Ui.App/Shell`), `SideBarView`+`SideBarComponent`+`SideBarLayout`+`McpServerStateVisual` (paint over `Harbor.Ui.App.Shell.SideBarState`; cached section/slot/scrollbar layout keyed by value-equal state, slot snapshot, theme and width; slot providers stay evaluated per paint through a value-compared tracker), `ContextSidebarRailView`+`ContextSidebarRailComponent` (cached collapsed context rail layout with expand hit region), `StatusPanel`+`StatusBarComponent` (cached footer row layout keyed by a value-equal segment snapshot, chrome/theme, width and mascot/hint reservation; tick-driven spinner/mascot glyphs and Fx crossfades stay post-paint overlays), `SessionTabStripPanel`+`SessionTabStripComponent`+`TabStripLayout`+`TabStripPlan` (cached tab/underline layout, hit regions and slide-settle props; plan memo and settle drain stay in the panel), `CommandPaletteView`+`CommandPaletteComponent` (paint/key forwarding only over a cached query/list/footer layout; palette state, reducer, controller, scorer, catalogs, keybinding rows and panel-row catalog live in `Harbor.Ui.App/Palette`), `ModelPickerOverlay`+`ModelPickerComponent` (paint/hit/key adapter only over a cached body layout with rail/row/free-toggle hit regions; state and controller live in `Harbor.Ui.App/ModelPicker`), `ProviderAuthOverlay`+`ProviderAuthOverlayComponent` (paint/hit/key adapter over a cached master-detail layout with provider/action hit regions; state and controller live in `Harbor.Ui.App/Auth`), `SessionPickerOverlay`+`SessionPickerComponent` (paint/hit/key forwarding only over a cached body layout with scope/row hit regions; picker state, controller, models and session-list projection live in `Harbor.Ui.App/SessionPicker`), `SettingsWindow`+`SettingsWindowComponent` (paint/hit adapter over a cached cell layout with category/search/control/suggestion hit regions and a value-equal props snapshot; settings state, catalog, preferences, shell-chrome config and panel shortcuts live in `Harbor.Ui.App/Settings`), `WelcomeSplashPanel`+`WelcomeSplashFooterComponent`+`WelcomeSplashHeader`+`WelcomeBackdropPainter`+`WelcomeSplashColor` (paint over the app welcome slice; static banner/model and cheat-sheet footer rows use a cached cell layout; scene choice/catalog, input projection and transition timing plan live in `Harbor.Ui.App/Welcome`; DSL/parser/painters and Kitty tiles stay here), `ToolCallBlock`+`ToolCallCardState`+`ToolCallCardPainter`+`ToolCallInfo`+`ToolResultBody`+`DiffRenderer`, `TimelineBlocks`, `SubAgentCardBlock`+`SubAgentCardTracker`+`SubAgentCardFeed`, `StreamingMarkdownBlock`/`AssistantMarkdownBlock`, `CompactionPillBlock`+`CompactionPillComponent`, `SelectionEngine`+`Scrollbar`, `TimelineRing`/`TimelineLayoutCache`, `GaugeBar`, `LeaderKeyRouter`+`WhichKeyHelpOverlay`+`WhichKeyHelpComponent` (thin adapters over `Harbor.Ui.App/Overlays` leader/which-key state; cached modal line layout and dismissal bindings), `JsonThemeLoader`/`ThemeFileWatcher`, `ImageBlock`+`MarkupPngBaker`, `TableBlock`, `ReadGroupBlock`, `PanelChrome`, `ComposerPanel`+`ComposerCardPainter`+`ComposerCardComponent`+`ComposerCardSurfaceComponent` (cached composer/welcome card chrome layouts; live prompt wrap/caret stays direct zero-alloc), `ContextBreakdownOverlay`+`ContextBreakdownComponent` (cached content layout behind the modal chrome over `ContextBreakdownUiState`), `ToastOverlay`+`ToastComponent` (cached strip layout over `ToastUiState` with direct fills under rows), `FilePickerView`+`FilePickerComponent` (paint/key adapter over `FilePickerController`/`FilePickerUiState`; cached query/list/preview/hint layout), `DialogOverlay`+`DialogOverlayComponent`+`DialogFormWidgets`+`DialogSelectListComponent` (paint/hit adapter over a cached modal layout with wrapped message, select scrollbar and approval body; select rows use a cached cell layout; form state lives in `Harbor.Ui.App`, editor/form primitives stay here), `ImageViewerOverlay`+`ImageViewerOverlayComponent` (paint/key adapter over `ImageViewerUiState`; cached inner header/fallback/hint layout), `MarkupOverlay`+`MarkupOverlayComponent` (key/mouse/paint adapter over store `MarkupOverlayState`; cached header/image-canvas/footer layout with ordered custom paint), `TabContextMenu`+`TabContextMenuComponent` (cached row layout, hit regions and key bindings), `FloatingTerminalOverlayLayer`+`FloatingTerminalPaneComponent` (cached header/scrollback layout keyed by session revision and box size), `SetupChecklistOverlay`+`SetupChecklistComponent` (cached content layout over `SetupChecklistController` state) (+`*Layer` для оверлеев; `OverlaySeatCoordinator` orders seats from `Harbor.Ui.App.Overlays.OverlayRegistry`, `FilePickerCatalog` moved to `Harbor.Ui.App/Overlays`); batch A (`SpinnerStrip`, `RetryCountdown`, `JpegProbe`, `ScrollableViewport`/`ScrollInfo`, `MascotMode`, `ToolOutputCollapse`, `ThinkingSummary`) переехал в Engine #1620; batch B (#1627, adapted) — `FuzzyMatcher`, `AutocompletePalette`, `AutocompleteMode`) | лента чата, shell-chrome (sidebar/rail/header), палитра, пикеры моделей/провайдеров/сессий, settings, тулы, темы (live-reload), выделение copy-on-select, оверлеи |
| Маскот | `Chat/Mascot/` (3: `MascotDirector`, `MascotPanel`, `AmbientMascot`) | #1619: декорация (кот в футере / отдельная панель) вынесена в собственную область; входных ссылок ровно две — `ChatScreenLayout` и `ChatScreenBridge`; `MascotModeEnv` живёт в `Generic/ChatLeaves/Widgets/MascotMode.cs`, а enum `MascotMode`/`MascotQuipMode` и настройки переехали в `Harbor.Ui.App/Settings` (ADR-088 S2); `MascotReaction` переехал в `Widgets/` (ADR-088 F6) |
| UI debug | moved to [`../Harbor.Tui.CellForge.UiDebug`](../Harbor.Tui.CellForge.UiDebug/README.md) (ADR-088 Phase 1); this renderer grants it `InternalsVisibleTo`; the shared Ctrl+P keybinding rows live in `Harbor.Ui.App/Palette/KeybindingsCatalog.cs` | #WP9: headless scenario engine, host/screen wiring, frame/damage and snapshot/tree capture with deterministic gallery artifacts; non-packable and excluded from AOT/shipping publish |
| Адаптер рендера | `CellForgeTuiRenderer.cs` (+ `CellForgeRenderContext`) | `ITuiRenderer`/`BaseTuiRenderer`-адаптер для event-driven пути (`HARBOR_TUI=cellforge`); проекция `UiState` в виджеты (`ProjectStateIntoWidgets`); контекст пишет через `AnsiWriter` |
| Store-адаптер и композиция | `Chat/Projection/ScreenProjectors.cs` (`IProjector<UiState>`, `ScreenProjectorRegistry`, `ChatScreenProjector`), `Generic/GenericScreenProjector.cs`, `Chat/Adapters/CellForgeViewport.cs` (`IUiViewport`) | ADR-088 F6: CellForge проецирует `UiState` в собственные модели экрана и виджеты; примитивы получают обычные view data + колбэки и не читают store/domain/IPC напрямую |

## Кадровой цикл (REPL)

Event-driven: кадр собирается только при пробуждении — ввод, событие агента или
спиннер-тик 80 мс в режиме Running. Пустые кадры DiffEngine отбрасывает сам.
Порядок кадра: `Solve → PrepareFrame → BeginFrame → Paint×panels → Flush`.

Клавиши: текст/Enter — промпт, Shift+Enter — новая строка (kitty), PageUp/PageDown
и колесо — скролл истории, Ctrl+C — прервать текущий ход агента, повторный Ctrl+C
(или пустой буфер дважды) — выход, EOF/Ctrl+D — выход после завершения хода.

## Shell (W16)

- Пресеты сайдбара: Left (по умолчанию), Right, Top, Rail, Off — в Settings
  (`Ctrl+,`) или в `settings` конфига; изменения применяются живьём. Там же
  `Sidebar side` переключает Left/Right. Расширенный сайдбар показывает только
  сессии (постоянного списка панелей нет) и использует визуальный язык context
  sidebar: панельная подложка, заголовок с линейкой, секции с точкой. Границу
  сайдбара можно тянуть мышью в диапазоне 22..40 колонок; ниже 22 или по
  `Ctrl+B` он сворачивается в 5-колоночный icon-rail, обратно — drag,
  двойной клик по границе или `Ctrl+B`. На ширине <100 сайдбар уходит в шапку;
  панели открываются по явной глобальной настройке в Settings → Panels:
  `Panel side` (`Left`/`Right`), `Placement` (`Side dock` / `Full page`) и
  `Panel width` (22..80, `0` = auto); ширина окна не переключает размещение
  между доком и страницей. По умолчанию док 36 колонок ниже 140 и 40 на 140+;
  границу дока можно тянуть мышью, ширина сохраняется в `panelDockWidth`, а
  чат-колонка всегда сохраняет минимум 40 колонок. Tab-полоса и строки сессий
  имеют `×` для закрытия, ПКМ открывает меню `Close` / `Close others` /
  `Close all`. Rail рисует собственный набор sharp-cell иконок Harbor (3×2
  блочные глифы, акцентная плитка и индикатор активного пункта, акцентная
  рамка фокуса) без зависимости от Nerd Font.
- Правый context sidebar (сессия/проект, cwd, модель/агент, токены/стоимость/
  контекст, изменённые файлы, LSP/MCP, plugin slots) живёт под шапкой на всю
  высоту main-колонки. 36 колонок по умолчанию (22..40), сворачивается в
  компактный rail `‹ CTX NN%` по границе, кликом по `›` в заголовке/рейлу или
  `Ctrl+Shift+B`; ширины и свёрнутость хранятся в `contextSidebarWidth` и
  `contextSidebarCollapsed`, редактируются в Settings → Appearance → Sidebar.
  Expanded показывается, когда main-колонка сохраняет ≥60 колонок и высота ≥30
  строк: 140×40 Left показывает 28+76+36; 108×34 Left/Right expanded скрывает
  его, а 108×34 Rail/Top/Off показывает expanded (5+67+36 или 72+36); 80×24
  скрывает expanded, а 5-колоночный rail остаётся доступен. Боковой док
  панели (слева или справа) скрывает context sidebar и возвращает его после
  закрытия; main-area page оставляет его, если помещается. В 3D/panel/kitty режиме маскот
  докируется вниз context sidebar, а при скрытии/сворачивании переходит в
  статус-футер; `mascot: off` и `hints: false` работают как раньше.
- Команды строго разделены: `/` — только Prompt/Session (`/model`, `/providers`,
  `/sessions`, `/agent`, `/new`, `/undo`, …), `Ctrl+P` — Workspace/App (панели,
  `Toggle sidebar`, Settings, Theme, Keybindings, Help, Quit, …). Palette-only
  команда, набранная через `/`, перенаправляет в `Ctrl+P`. Палитра `Ctrl+P`
  группируется заголовками `Panels` / `Workspace` / `App` без повтора
  категории в строках; `Keybindings` — компактный справочник клавиш по задачам.
- `/model` (`Ctrl+M`) — единый пикер моделей: global `All providers` первым,
  потом провайдеры/`Recent`/`Favorites`, колонки провайдера, контекста,
  `$in / $out` цены и `FREE`/`paid`, фильтр `Free only` (`F`/клик).
- `/providers` — master-detail auth modal: список провайдеров, masked-поле
  ключа с перехватом bracketed paste, action-row `↗ Open key page` / `copy URL`
  (`Tab`, клик, `Ctrl+O`), сохранение через `AuthStore` в
  `~/.harbor/config.json → apiKeys.<provider>`, состояния Saved/Error.
- `/sessions` (`Ctrl+S`) — picker с поиском по заголовку/метаданным, scope
  `Current project`/`All projects`, группами `Pinned`/`Today`/`Earlier`,
  preview (`Space`), inline rename (`Ctrl+R`), delete ×2 (`Del`), new (`Ctrl+N`),
  pin (`Ctrl+P`) и busy-guard.
- Панели (10 встроенных, включая Tools и Terminal, opt-in и plugin-панели;
  сессии живут в левом сайдбаре: `Enter` открыть, `p` закрепить, `r`
  переименовать, `d` дважды удалить)
  берутся из `Harbor.Ui.App.Panels.IPanelRegistry`/`HarborPanelCatalog`; провайдеры,
  строки, шорткаты и декодеры живут в `Harbor.Ui.App/Panels`, а CellForge
  (`CellForgePanelAdapter`/dock) только рисует, хитит и маршрутизирует клавиши по
  store-backed проекциям; данные панелей и file tree идут через
  `IPanelDataGateway`/`IHarborPanelDataClient`. Одновременно активна одна панель (открытие или
  фокус другой закрывает предыдущую). Открытие через `Ctrl+P`, пикер
  `/panels` (`Enter` открывает/фокусирует, `Space` переключает), `Ctrl+Shift+D`,
  иконка панелей в Rail и стабильные шорткаты по умолчанию (`Alt+1..8`, Tools `Alt+T`,
  Terminal `Ctrl+backtick`); шорткаты переназначаются в Settings → Panels, отключённые
  панели скрыты из палитры/пикера и не срабатывают по горячей клавише. Все
  панели закрыты после запуска; размещение — явная глобальная настройка
  `Panel side`/`Side dock`/`Full page` + `Panel width` с inline-превью
  80/108/140 в Settings → Panels (применяется живьём за модальным окном, не
  меняется от ресайза); граница дока тянется мышью до 22..80 колонок с
  сохранением в `panelDockWidth`. Открытие
  любой панели сразу даёт ей фокус ввода; в заголовке панели есть кликабельный
  `[x] close`, клик вне панели возвращает фокус композеру, не закрывая её.
  `Tab` циклит composer → sidebar → active panel → composer; `Esc` или `q`
  закрывает панель с фокусом, иначе приоритет отмены остаётся у композера или
  модалки, а незафокушенный док остаётся открытым. На входе shell включает
  kitty keyboard disambiguation (с legacy fallback), поэтому `Ctrl+Shift+D`,
  `Alt+1..8`, Tools `Alt+T` и Terminal `Ctrl+backtick` работают в Ghostty.
  Содержимое панелей рисуется на поверхности `Panel`, как правый сайдбар:
  акцентные заголовки секций, приглушённые подсказки, цветовые статусы и
  полоса выбора `▌`. Списки поддерживают `j/k` или стрелки, `PgUp/PgDn`,
  `Home/End`; действия по Enter, фильтры, обновление и детали перечислены в
  футере каждой панели (Help открывает панель или подставляет slash-команду,
  File Tree показывает полный корень каталога и подгружает раскрытые
  каталоги по требованию, прикрепляет файл как `@path`; Logs подсвечивает
  уровни/время/фильтр/выбранную строку и фильтрует/очищает буфер). Сессии
  живут в левом сайдбаре: `Enter` открыть, `p` закрепить, `r` переименовать,
  `d` дважды удалить (активная сессия защищена).
- Accessibility: `settings.mascot = "off"` и `settings.hints = false` уважаются
  shell и оверлеями; reduced motion замораживает анимации.

## Терминалы

Требования: VT100+ последовательности, UTF-8. Полный опыт — xterm-совместимые
терминалы с поддержкой bracketed paste (kitty, alacritty, wezterm, iTerm2,
GNOME Terminal, Windows Terminal*). Деградация явная: без 256 цветов/юникода
спиннер и статусы остаются читаемыми, но упрощаются. Внутри tmux/screen kitty
не пушится по дизайну (§2.5 design-doc).

\* Windows: bring-up идёт по issue #1249; slice 2 — raw-режим по умолчанию
(`WindowsVtModeController`), opt-out через `HARBOR_CELLFORGE_WINDOWS=0`.

## Разработка

```bash
dotnet run --project tests/Harbor.Tui.CellForge.Tests -c Release --no-build    # unit/golden тесты движка
dotnet run --project tests/Harbor.Tui.CellForge.PtyTests -c Release --no-build # L2: реальный процесс в псевдотерминале (CE-5)
dotnet run --project tests/Harbor.App.Cli.Tests -c Release --no-build         # E2E-smoke полного REPL-цикла
HARBOR_UPDATE_GOLDENS=1 dotnet exec <test.dll>        # пересев golden-фикстур
```

Golden-фикстуры: `tests/fixtures/celldiff/*.golden.txt`.

## Dependencies

| Reference | Why |
|-----------|-----|
| `Harbor.Tui.CellForge.Engine` | terminal input/parsing/capability/cell-diff leaf |
| `Harbor.Tui.CellForge.Primitives` | generic widgets/forms/layout/chrome/input and neutral `GenericPalette` |
| `Harbor.Tui.CellForge.Syntax` | tokenizer, language registry and theme loading |
| `Harbor.Tui.CellForge.Prompts` | list/form prompt engines |
| `Harbor.Abstractions`, `Harbor.Extensions` | contracts and guard helpers used by the chat shell |
| `Harbor.Ui.Framework.Rendering` / `.State` / `.Services` / `.ViewModels` / `.Abstractions` | shared TEA store, rendering and panel surfaces |
| `Harbor.Ui.App` | Harbor projection, palettes, services and session orchestration (ADR-088 F2/F3) |
| `Harbor.Terminal.Abstractions` | `ITuiRenderer` adapter contract |
| `Harbor.DesignSystem` | HDS v1 token catalog and `ChatPalette` |
| `Harbor.CodeGen` | build-time markup generator (analyzer; no runtime assembly) |

The 13 `Generic/ChatLeaves/` files, the host/projector adapters
(`GenericTuiRenderer`, `GenericScreenProjector`), `GenericTreeSnapshotAdapter`
and the Syntax-backed `DocumentView`/`DocumentAdapters` stay in this project.
