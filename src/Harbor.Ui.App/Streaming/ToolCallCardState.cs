using System.Text.Json;
using CSharpFunctionalExtensions;
using Harbor.Ui.App.State;
using Harbor.Ui.Framework.Rendering.Widgets;
using FrameworkStatusMappers = Harbor.Ui.App.ViewModels.StatusMappers;
using VmToolCall = Harbor.Ui.App.ViewModels.ToolCallViewModel;

namespace Harbor.Ui.App.Streaming;

/// <summary>
///     Owns a tool card's lifecycle and result state: running/completed/stopped
///     transitions (first terminal state wins), the result body, the one-shot
///     paint fragments computed at completion, parsed diff lines and the
///     framework view-model snapshot. CellForge's tool-card block binds to this
///     object for paint/measure/hit-testing and owns only widget geometry; card
///     expansion and live-suffix state live here with the semantic state.
/// </summary>
public sealed class ToolCallCardState
{
    private const char PendingGlyph = '◌';
    private const char RunningGlyph = '⚙';
    private const char OkGlyph = '✔';
    private const char ErrorGlyph = '✖';
    private const char CancelledGlyph = '⊘';
    private const char TimedOutGlyph = '⧗';
    private static readonly string[] PathArgKeys = ["path", "file_path", "filePath", "file"];

    private readonly ToolCallInfo _info;
    private readonly string _argsRowText;
    private readonly string _headerArgsText;

    private ToolCallState _status;
    // The block has no body until Complete() — a state, not a missing value. It was
    // a bare `ToolResultBody?` with four `!` suppressions in the paint/measure path
    // (each one a place where the `is null` guard lived in a DIFFERENT method than the
    // deref, so the compiler could not see it) (#592).
    private Maybe<ToolResultBody> _body;

    // ENG10 #282: one-shot paints — transition-computed strings, never
    // per-frame heap objects. Assigned once at construction or first
    // completion; Paint only slices spans over them.
    private string _durationText = string.Empty;
    private string _pillText = string.Empty;
    private string? _outcomeText;
    private string _diffAddText = string.Empty;
    private string _diffDelText = string.Empty;
    private string[] _diffHeaderLines = [];
    private IReadOnlyList<DiffLine> _diffLines = [];

    /// <summary>Creates the running card state for one tool invocation.</summary>
    public ToolCallCardState(in ToolCallInfo info)
    {
        _info = info;
        _status = ToolCallState.Running;
        _argsRowText = "  args: " + ArgsFullText;
        _headerArgsText = FormatHeaderArgs(info.ArgsSummary);
    }

    private static string FormatHeaderArgs(string raw)
    {
        if (string.IsNullOrEmpty(raw) || raw[0] != '{')
        {
            return raw;
        }

        try
        {
            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return raw;
            }

            foreach (string key in PathArgKeys)
            {
                if (doc.RootElement.TryGetProperty(key, out JsonElement value)
                    && value.ValueKind == JsonValueKind.String
                    && value.GetString() is { Length: > 0 } path)
                {
                    return path;
                }
            }
        }
        catch (JsonException)
        {
            // Malformed args stay visible verbatim rather than disappearing.
        }

        return raw;
    }

    /// <summary>
    /// Lifecycle phase of the call, in the single shared
    /// <see cref="ToolCallState" /> vocabulary (#567).
    /// </summary>
    public ToolCallState Status => _status;

    /// <summary>
    ///     The tool result, or <see cref="Maybe{T}.None" /> while the call is still
    ///     running. A <see cref="Maybe{T}" /> forces every consumer to handle the
    ///     running case, which a nullable only documented.
    /// </summary>
    public Maybe<ToolResultBody> Body => _body;

    /// <summary>
    ///     Framework-level <see cref="VmToolCall" /> snapshot for this call.
    ///     Bridges the streaming state into the shared
    ///     <c>Harbor.Ui.App.ViewModels</c> vocabulary so renderers bind the same
    ///     status, duration and diff surface. <see cref="Status" /> passes
    ///     straight through; both sides speak <see cref="ToolCallState" />.
    /// </summary>
    public VmToolCall ViewModel => new()
    {
        Id = _info.Id,
        ToolName = _info.ToolName,
        ArgsPreview = _info.ArgsSummary,
        Status = _status,
        ResultPreview = _body.HasValue ? _body.Value.Output : string.Empty,
        Duration = _body.HasValue ? _body.Value.Duration : TimeSpan.Zero,
        IsDiffTool = _info.DiffFull is not null,
        DiffFilePath = _info.FilePath,
        DiffPreview = _info.DiffPreview,
        DiffFull = _info.DiffFull,
    };

    /// <summary>
    /// Short status pill label via <c>StatusMappers.ToolCallStateToPill</c>
    /// (<c>"running"</c> / <c>"ok"</c> / <c>"err"</c> / <c>"cancelled"</c> /
    /// <c>"timeout"</c>).
    /// </summary>
    public string StatusPill => FrameworkStatusMappers.ToolCallStateToPill(_status);

    /// <summary>
    /// Resource key for the status brush via
    /// <c>StatusMappers.ToolCallStateToBrushKey</c> (e.g. <c>"MochaGreen"</c>).
    /// Consumed by projector-level style mapping (CF-D-005); cell paint keeps
    /// using <c>ChatPalette</c> styles (the single cell source of truth).
    /// </summary>
    public string StatusBrushKey => FrameworkStatusMappers.ToolCallStateToBrushKey(_status);

    public ToolCallInfo Info => _info;

    /// <summary>Full args text for the expanded row (falls back to the short summary).</summary>
    public string ArgsFullText => _info.ArgsFull ?? _info.ArgsSummary;

    public string ArgsRowText => _argsRowText;

    public string HeaderArgsText => _headerArgsText;

    /// <summary>Completed outcome fragment for group rows
    /// (<c>"ok 12ms"</c> / <c>"error &lt;1ms"</c>); null while running.
    /// Computed once at completion — group paint slices it span-wise.</summary>
    public string? OutcomeText => _outcomeText;

    public string DurationText => _durationText;

    public string PillText => _pillText;

    public string DiffAddText => _diffAddText;

    public string DiffDelText => _diffDelText;

    public string[] DiffHeaderLines => _diffHeaderLines;

    public IReadOnlyList<DiffLine> DiffLines => _diffLines;

    /// <summary>
    ///     Whether the card is expanded. Expansion is semantic card state; the
    ///     CellForge block delegates its <c>IsExpanded</c> contract here.
    /// </summary>
    public bool IsExpanded { get; private set; }

    /// <summary>Flips <see cref="IsExpanded" /> (feed Enter/click path).</summary>
    public void ToggleExpanded() => IsExpanded = !IsExpanded;

    /// <summary>Sets <see cref="IsExpanded" /> explicitly (host-driven focus path).</summary>
    public void SetExpanded(bool expanded) => IsExpanded = expanded;

    /// <summary>
    ///     Live one-line header suffix for task cards ([UX5] #265): the current
    ///     child tool while running (<c>› read</c>), the retry fraction
    ///     (<c>↻ read 1/3</c>), or the finished tally (<c>· 3 toolcalls</c>).
    ///     Null/empty hides the suffix; non-task cards never set it.
    /// </summary>
    public string? LiveSuffix { get; set; }

    /// <summary>True while <see cref="LiveSuffix" /> reports a retry.</summary>
    public bool LiveSuffixIsError { get; set; }

    /// <summary>Completes the card; idempotent — first result wins.</summary>
    public void Complete(ToolResultBody body)
    {
        if (_body.HasValue)
        {
            return;
        }

        _body = Maybe.From(body);
        _status = body.IsError ? ToolCallState.Error : ToolCallState.Success;
        CacheTransitionPaintFragments();
    }

    /// <summary>
    /// Ends the card in a terminal state that produced no result —
    /// <see cref="ToolCallState.Cancelled"/> or
    /// <see cref="ToolCallState.TimedOut"/>. Idempotent — first terminal wins,
    /// so a late <c>ToolExecutionEnd</c> cannot resurrect a stopped card.
    /// </summary>
    /// <remarks>
    ///     Before #567 a stopped call had no way out of
    ///     <see cref="ToolCallState.Running"/>: <see cref="Complete"/> was the
    ///     only exit and it needs a result, so the card kept the running glyph
    ///     and spun forever.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">
    ///     <paramref name="terminal"/> is not a terminal state — stopping a
    ///     card in a non-terminal phase is a bug, not a no-op. This is the one
    ///     entry point where the value arrives from outside the class, so it
    ///     cannot be routed through the throw-on-undeclared-member switch the
    ///     paint path uses.
    /// </exception>
    public void Stop(ToolCallState terminal, string? reason = null)
    {
        if (!terminal.IsTerminal())
        {
            throw new ArgumentOutOfRangeException(
                nameof(terminal),
                terminal,
                $"Stop() needs a terminal ToolCallState; '{terminal}' is non-terminal.");
        }

        if (_body.HasValue)
        {
            return;
        }

        _body = Maybe.From(new ToolResultBody(reason ?? string.Empty, isError: false, TimeSpan.Zero));
        _status = terminal;
        CacheTransitionPaintFragments();
    }

    // ENG10 #282: transition-computed paint fragments — Paint slices
    // spans over these instead of interpolating per frame. Cells identical
    // to the former $" ({DurationToText})" / $" [{StatusPill}]" runs.
    private void CacheTransitionPaintFragments()
    {
        var body = _body.Value;
        _durationText = FrameworkStatusMappers.DurationToText(body.Duration);
        _pillText = " [" + StatusPill + "]";
        _outcomeText = OutcomeWord(_status) + " " + ToolResultBody.FormatDuration(body.Duration);
        if (body.DiffText is { Length: > 0 } diff)
        {
            int adds = 0, dels = 0;
            var rest = diff.AsSpan();
            while (!rest.IsEmpty)
            {
                int nl = rest.IndexOf('\n');
                var line = nl < 0 ? rest : rest[..nl];
                rest = nl < 0 ? default : rest[(nl + 1)..];
                if (line.Length == 0)
                {
                    continue;
                }

                if (line[0] == '+' && !line.StartsWith("+++ "))
                {
                    adds++;
                }
                else if (line[0] == '-' && !line.StartsWith("--- "))
                {
                    dels++;
                }
            }

            _diffAddText = adds > 0 ? "+" + adds : string.Empty;
            _diffDelText = dels > 0 ? "-" + dels : string.Empty;
            if (UnifiedDiffParser.LooksLikeDiff(diff))
            {
                _diffLines = UnifiedDiffParser.Parse(diff);
            }

            _diffHeaderLines = SplitHeaderLines(body.DiffHeader);
        }
    }

    private static string[] SplitHeaderLines(string? header)
    {
        if (string.IsNullOrEmpty(header))
        {
            return [];
        }

        var lines = new List<string>(4);
        int start = 0;
        while (start <= header.Length)
        {
            int nl = header.IndexOf('\n', start);
            int end = nl < 0 ? header.Length : nl;
            int len = end - start;
            if (len > 0 && header[end - 1] == '\r')
            {
                len--;
            }

            lines.Add(header.Substring(start, len));
            if (nl < 0)
            {
                break;
            }

            start = nl + 1;
        }

        return lines.ToArray();
    }

    /// <summary>
    /// Group-row outcome fragment for a terminal state. Every member named
    /// explicitly; an undeclared value throws rather than being silently worded
    /// "running" (#567). The Success/Error words are pinned by
    /// <c>ToolCallBlockMapperTests</c> and stay byte-identical.
    /// </summary>
    public static string OutcomeWord(ToolCallState state) => state switch
    {
        ToolCallState.Success => "ok",
        ToolCallState.Error => "error",
        ToolCallState.Cancelled => "cancelled",
        ToolCallState.TimedOut => "timeout",
        ToolCallState.Pending or ToolCallState.Running => "running",
        _ => throw ToolCallStateExtensions.Undeclared(state)
    };

    /// <summary>
    /// Single glyph per <see cref="ToolCallState"/>, shared by the tool-card
    /// painter and plain-text pipe so both can never disagree about a call's
    /// state. Every member named explicitly (#567).
    /// </summary>
    public char StatusGlyph => _status switch
    {
        ToolCallState.Pending => PendingGlyph,
        ToolCallState.Running => RunningGlyph,
        ToolCallState.Success => OkGlyph,
        ToolCallState.Error => ErrorGlyph,
        ToolCallState.Cancelled => CancelledGlyph,
        ToolCallState.TimedOut => TimedOutGlyph,
        _ => throw ToolCallStateExtensions.Undeclared(_status)
    };

    /// <summary>True when a diff body is present (completion supplied <c>DiffText</c>).</summary>
    public bool HasDiffText => _body.HasValue && _body.Value.DiffText is not null;
}
