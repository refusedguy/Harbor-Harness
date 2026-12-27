namespace Harbor.Tui.AnsiPlain;

using Harbor.Terminal.Abstractions;
using Harbor.Terminal.Abstractions.Renderers;
using Harbor.Terminal.Abstractions.Views;
using Harbor.Tui.AnsiPlain.EscapeCodes;
using Harbor.Ui.Framework.State;
using Microsoft.Extensions.Logging;

/// <summary>
///     Unified streaming TUI renderer — the shared event-driven pipeline
///     behind the <c>ansi</c> and <c>plain</c> backends (renderer-unification
///     sprint Phase 4). All styling and terminal control flow through an
///     <see cref="IEscapeCodeStrategy"/>, so the render logic exists exactly
///     once: <see cref="AnsiTuiRenderer"/> selects
///     <see cref="AnsiEscapeStrategy"/> for real terminals, and
///     <see cref="PlainTuiRenderer"/> selects <see cref="NullEscapeStrategy"/>
///     for pipes, CI logs, accessibility and files.
/// </summary>
/// <remarks>
///     <para>
///         <b>Inheritance is intentional:</b> this class is unsealed so that
///         specialized renderers (e.g. <c>SixelTuiRenderer</c> in
///         <c>Harbor.Tui.Sixel</c>) can extend the ANSI mode and reuse the
///         streaming token feed while adding image-emission hooks.
///     </para>
/// </remarks>
public partial class AnsiPlainTuiRenderer : BaseTuiRenderer
{
    private readonly bool _ownsWriter;
    private readonly TextWriter _writer;
    private readonly UiStore<UiState, AppMsg, TuiEffect> _store;
    // #2640: one owner of stdin for this renderer's lifetime. The source
    // shared with CellForge (#2639) lets cancellation detach this caller
    // without orphaning a second reader that steals the next prompt's line.
    private readonly Lazy<StdinLineSource> _stdin = new(() => new StdinLineSource());

    private protected AnsiPlainTuiRenderer(
        TextWriter writer,
        bool ownsWriter,
        IEscapeCodeStrategy strategy,
        ILogger logger,
        UiStore<UiState, AppMsg, TuiEffect>? store = null)
        : base(logger)
    {
        // Issue #77: the DI-shared store is injected by the composition root
        // (TuiModule) so chat writes land in the same instance the
        // RendererPipeline restores from. Null keeps the previous behaviour
        // (private store) for tests and non-composed hosts.
        _store = store ?? ChatAppReducer.CreateStore();
        _writer = writer;
        _ownsWriter = ownsWriter;
        Context = new AnsiPlainRenderContext(
            writer,
            strategy,
            static () => Console.WindowWidth,
            static () => Console.WindowHeight,
            logger);
        RegisterEventHandlers();
    }

    /// <summary>TEA store owning the <see cref="UiState"/> snapshot (test seam).</summary>
    internal UiStore<UiState, AppMsg, TuiEffect> Store => _store;

    /// <summary>The escape-code strategy driving this renderer instance.</summary>
    public IEscapeCodeStrategy Strategy => ((AnsiPlainRenderContext)Context).Strategy;

    public override ITuiRenderContext Context { get; }

    protected override bool ShouldRenderPlacement(TuiViewPlacement placement, AgentEvent @event)
    {
        // Chat history and the input prompt are handled live by the line REPL
        // (tokens stream directly, the prompt is written by ReadLineAsync). Only
        // the status bar and diff overlay are rendered through the builtin views.
        if (placement is TuiViewPlacement.ChatHistory or TuiViewPlacement.Input) return false;
        return base.ShouldRenderPlacement(placement, @event);
    }

    public override async Task RenderAsync(AgentEvent @event, CancellationToken ct = default)
    {
        // Issue #77: every chat write lands in the DI-shared UiStore so the
        // pipeline can restore the snapshot across renderer swaps.
        _store.Dispatch(new ChatAppMsg.Agent(@event));
        // Live output is painted by the registered IAgentEventHandlers (issue
        // #185 visitor registry); everything else (status bar, finalized chat
        // history, diff overlay) renders through the builtin views in
        // BaseTuiRenderer.
        await DispatchToHandlersAsync(@event, ct).ConfigureAwait(false);
        await base.RenderAsync(@event, ct).ConfigureAwait(false);
    }

    private void RegisterEventHandlers()
    {
        RegisterHandler(new AssistantStreamHandler());
        RegisterHandler(new ToolStartHandler());
        RegisterHandler(new CompactionHandler());
        RegisterHandler(new AgentErrorHandler());
    }

    /// <summary>Live assistant stream: start banner, token deltas, end newline.</summary>
    private sealed class AssistantStreamHandler : IAgentEventHandler
    {
        public bool CanHandle(AgentEvent @event) =>
            @event is MessageStartEvent or MessageUpdateEvent or MessageEndEvent;

        public Task HandleAsync(AgentEvent @event, ITuiRenderContext context, CancellationToken ct = default)
        {
            switch (@event)
            {
                case MessageStartEvent:
                    context.WriteColored("[assistant] ", TuiColor.Cyan);
                    break;

                case MessageUpdateEvent mu:
                    RenderLiveToken(mu.LlmEvent, context);
                    break;

                case MessageEndEvent:
                    context.WriteLine();
                    break;
            }

            return Task.CompletedTask;
        }
    }

    /// <summary>Tool-call start line (emitted live, not accumulated in chat history).</summary>
    private sealed class ToolStartHandler : IAgentEventHandler
    {
        public bool CanHandle(AgentEvent @event) => @event is ToolExecutionStartEvent;

        public Task HandleAsync(AgentEvent @event, ITuiRenderContext context, CancellationToken ct = default)
        {
            var tes = (ToolExecutionStartEvent)@event;
            context.WriteLine();
            context.WriteColored($"→ {tes.ToolName}", TuiColor.Blue);
            // #1111: args come from the model and are attacker-controlled —
            // strip terminal control characters (incl. ESC) so an embedded
            // sequence (e.g. "\x1b[2J") can never execute in the terminal.
            // Empty payloads skip GetRawText (one string alloc per tool-start
            // event); the literal keeps the "{}"-filter below behavior-identical.
            string args = EmptyPayloadLiteral(tes.Args) ?? SanitizeForTerminal(tes.Args.GetRawText());
            if (!string.IsNullOrEmpty(args) && args != "{}")
            {
                context.WriteStyled($" {args}", TuiStyle.Dim);
            }

            context.WriteLine();
            return Task.CompletedTask;
        }

        /// <summary>
        ///     Drops terminal control characters (C0 incl. ESC, DEL, C1) while
        ///     keeping <c>\n</c>/<c>\t</c> and all printable text, so model-
        ///     supplied args paint as inert text, never as escape sequences.
        ///     Fast path returns the input untouched when there is nothing to
        ///     strip (the common case — plain JSON args).
        /// </summary>
        private static string SanitizeForTerminal(string text)
        {
            int dirty = -1;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c != '\n' && c != '\t' && char.IsControl(c))
                {
                    dirty = i;
                    break;
                }
            }

            if (dirty < 0)
            {
                return text;
            }

            var sb = new StringBuilder(text.Length);
            sb.Append(text, 0, dirty);
            for (int i = dirty; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '\n' || c == '\t' || !char.IsControl(c))
                {
                    sb.Append(c);
                }
            }

            return sb.ToString();
        }

        /// <summary>Empty object/array payload without materializing
        /// <c>GetRawText</c> (struct-enumerator probe, zero allocation).
        /// Returns null for anything non-empty — the caller falls through to
        /// the raw text exactly as before.</summary>
        private static string? EmptyPayloadLiteral(JsonElement args)
        {
            if (args.ValueKind == JsonValueKind.Array && args.GetArrayLength() == 0)
            {
                return "[]";
            }

            if (args.ValueKind == JsonValueKind.Object && !args.EnumerateObject().MoveNext())
            {
                return "{}";
            }

            return null;
        }
    }

    /// <summary>Compaction lifecycle lines.</summary>
    private sealed class CompactionHandler : IAgentEventHandler
    {
        // #840: the third member. CanHandle used to name started and completed
        // and not failed, so a compaction that fell back to truncation wrote
        // nothing at all — in the renderer whose output a CI transcript diff
        // compares, that is byte-identical to a run that never compacted.
        public bool CanHandle(AgentEvent @event) =>
            @event is CompactionStartedEvent or CompactionCompletedEvent or CompactionFailedEvent;

        public Task HandleAsync(AgentEvent @event, ITuiRenderContext context, CancellationToken ct = default)
        {
            switch (@event)
            {
                case CompactionStartedEvent:
                    context.WriteLine();
                    context.WriteStyled("[compacting context...]", TuiStyle.Dim);
                    context.WriteLine();
                    break;

                case CompactionCompletedEvent cc:
                    context.WriteStyled($"[compacted: pruned {cc.PrunedMessageCount} msgs, saved ~{cc.TokensSaved} tokens in {cc.Duration.TotalSeconds:F1}s]", TuiStyle.Dim);
                    context.WriteLine();
                    break;

                // Not the sibling's Dim: StatusBarView already maps the
                // compaction state to yellow, and a session that silently lost
                // history deserves a step up from routine lifecycle chatter.
                // The plain strategy emits no colour, so HARBOR_TUI=plain's
                // bytes are identical either way — the sentence is what carries
                // this, not the styling.
                case CompactionFailedEvent cf:
                    context.WriteLine();
                    context.WriteColored($"[{CompactionLifecycleLines.Failed(cf.Error)}]", TuiColor.Yellow);
                    context.WriteLine();
                    break;
            }

            return Task.CompletedTask;
        }
    }

    /// <summary>Agent error line.</summary>
    private sealed class AgentErrorHandler : IAgentEventHandler
    {
        public bool CanHandle(AgentEvent @event) => @event is AgentErrorEvent;

        public Task HandleAsync(AgentEvent @event, ITuiRenderContext context, CancellationToken ct = default)
        {
            var err = (AgentErrorEvent)@event;
            context.WriteLine();
            context.WriteColored($"[error] {err.Message}", TuiColor.Red);
            context.WriteLine();
            return Task.CompletedTask;
        }
    }

    private static void RenderLiveToken(LlmEvent evt, ITuiRenderContext ctx)
    {
        switch (evt)
        {
            case TextDeltaEvent td:
                ctx.Write(td.Delta);
                break;

            case ThinkingDeltaEvent thd:
                ctx.WriteStyled(thd.Delta, TuiStyle.Dim | TuiStyle.Italic);
                break;

            case ToolCallDeltaEvent tcd:
                ctx.WriteStyled(tcd.ArgsDelta, TuiStyle.Dim);
                break;
        }
    }

    public override async Task<Maybe<string>> ReadLineAsync(string prompt, CancellationToken ct = default)
    {
        Context.ShowCursor();
        try
        {
            Context.WriteColored(prompt, TuiColor.Green);
            Context.Flush();
            // Prompt writing, cursor handling and the Maybe<string> EOF shape
            // are unchanged (#589). Only the blocking read moves behind the
            // shared, cancellation-aware stdin owner (#2639, #2640).
            return await _stdin.Value.ReadLineAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            Context.HideCursor();
        }
    }

    public override Task<Result> WriteAsync(string text, CancellationToken ct = default)
    {
        Context.Write(text);
        return Task.FromResult(Result.Success());
    }

    public override Task<Result> WriteLineAsync(string? text = null, CancellationToken ct = default)
    {
        Context.WriteLine(text);
        return Task.FromResult(Result.Success());
    }

    public override Task<Result> ClearAsync(CancellationToken ct = default)
    {
        // Strategy-aware: ANSI mode emits the clear-screen sequence; the null
        // strategy yields a no-op, which is the safe behavior for redirected
        // output (Console.Clear throws on pipes).
        Context.Clear();
        return Task.FromResult(Result.Success());
    }

    public override void Dispose()
    {
        Context.ShowCursor();
        if (_ownsWriter)
        {
            _writer.Dispose();
        }
        else
        {
            _writer.Flush();
        }

        if (_stdin.IsValueCreated)
        {
            _stdin.Value.Dispose();
        }

        base.Dispose();
    }
}

/// <summary>
///     Render context for the unified renderer — writes every styled/cursor
///     operation through an <see cref="IEscapeCodeStrategy"/> into a
///     <see cref="TextWriter"/>.
/// </summary>
internal sealed class AnsiPlainRenderContext : ITuiRenderContext
{
    private readonly TextWriter _writer;
    private readonly Func<int> _width;
    private readonly Func<int> _height;
    private readonly ILogger? _logger;

    public AnsiPlainRenderContext(TextWriter writer, IEscapeCodeStrategy strategy)
        : this(writer, strategy, static () => Console.WindowWidth, static () => Console.WindowHeight)
    {
    }

    public AnsiPlainRenderContext(
        TextWriter writer,
        IEscapeCodeStrategy strategy,
        Func<int> width,
        Func<int> height)
        : this(writer, strategy, width, height, null)
    {
    }

    /// <summary>
    ///     Internal logging seam. The public constructors stay unchanged (public
    ///     API freeze); the renderer passes its logger so a failed console-size
    ///     probe is no longer a bare fallback to 80×24.
    /// </summary>
    internal AnsiPlainRenderContext(
        TextWriter writer,
        IEscapeCodeStrategy strategy,
        Func<int> width,
        Func<int> height,
        ILogger? logger)
    {
        _writer = writer;
        _width = width;
        _height = height;
        _logger = logger;
        Strategy = strategy;
    }

    public IEscapeCodeStrategy Strategy { get; }

    public int Width
    {
        get
        {
            try
            {
                return _width();
            }
            catch (Exception ex)
            {
                // Hot path (read per frame): never log above Trace, and only
                // after the level guard so a healthy terminal pays no cost.
                if (_logger is { } logger && logger.IsEnabled(LogLevel.Trace))
                {
                    AnsiPlainRenderContextLog.ConsoleSizeUnavailable(logger, ex, "Width", 80);
                }

                return 80;
            }
        }
    }

    public int Height
    {
        get
        {
            try
            {
                return _height();
            }
            catch (Exception ex)
            {
                if (_logger is { } logger && logger.IsEnabled(LogLevel.Trace))
                {
                    AnsiPlainRenderContextLog.ConsoleSizeUnavailable(logger, ex, "Height", 24);
                }

                return 24;
            }
        }
    }

    public bool SupportsColor => Strategy.SupportsColor;

    public void Write(string text) => _writer.Write(text);

    public void WriteLine(string? text = null) => _writer.WriteLine(text ?? string.Empty);

    public void WriteColored(string text, TuiColor foreground, TuiColor? background = null)
    {
        if (!Strategy.SupportsColor)
        {
            _writer.Write(text);
            return;
        }

        string fg = Strategy.Foreground(foreground);
        string bg = background.HasValue ? Strategy.Background(background.Value) : string.Empty;
        // RenderDelta calls this once per TextDeltaEvent. Writing the pieces
        // separately avoids a text-sized interpolated string per delta; the
        // emitted bytes are byte-for-byte the same.
        _writer.Write(fg);
        _writer.Write(bg);
        _writer.Write(text);
        _writer.Write(Strategy.Reset);
    }

    public void WriteStyled(string text, TuiStyle style)
    {
        string codes = Strategy.Style(style);
        if (codes.Length == 0)
        {
            _writer.Write(text);
            return;
        }

        // Same hot path as above: ESC[ + codes + 'm', the text and the reset
        // go out as separate writes, with no interpolation over the delta.
        _writer.Write("\x1b[");
        _writer.Write(codes);
        _writer.Write('m');
        _writer.Write(text);
        _writer.Write(Strategy.Reset);
    }

    public void SetCursorPosition(int row, int col) => _writer.Write(Strategy.CursorPosition(row, col));

    public void ClearLine() => _writer.Write(Strategy.ClearLine);

    public void Clear() => _writer.Write(Strategy.ClearScreen);

    public void HideCursor() => _writer.Write(Strategy.HideCursor);

    public void ShowCursor() => _writer.Write(Strategy.ShowCursor);

    public void EnterAlternateScreen() => _writer.Write(Strategy.EnterAlternateScreen);

    public void ExitAlternateScreen() => _writer.Write(Strategy.ExitAlternateScreen);

    public void Flush() => _writer.Flush();
}

/// <summary>
///     SG: BCL <c>[LoggerMessage]</c> delegates for
///     <see cref="AnsiPlainRenderContext" />. Trace only: the size properties
///     are read on the frame path, so callers guard with
///     <c>IsEnabled(LogLevel.Trace)</c>.
/// </summary>
internal static partial class AnsiPlainRenderContextLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Trace, Message = "Console {Dimension} probe failed; using fallback {Fallback}")]
    public static partial void ConsoleSizeUnavailable(ILogger logger, Exception ex, string dimension, int fallback);
}
