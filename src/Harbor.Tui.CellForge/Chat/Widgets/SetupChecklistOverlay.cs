using Harbor.Tui.CellForge.Rendering;
using Harbor.Ui.App.Overlays;
using Harbor.Ui.App.Projection;
using Harbor.Ui.Framework.Strings;
using Harbor.Ui.App.Strings;

namespace Harbor.Tui.CellForge.Widgets;

// KILLER_FEATURES §2.7 Feature 9 (issue #383): the cell-native setup-guide
// modal — a centered checklist with a `✓`/`○` marker per task plus a
// `GaugeBar` progress indicator (`3/5`) driven by the same pure model. Uses the
// existing `GaugeBar` primitive and the dialog modal language (rounded box,
// panel fill, accent title); no new widget family, no new theme tokens.
//
// Hidden paint is a no-op so steady-state frames and goldens stay
// byte-identical until the host shows it.
// Thread model: `SetModel`/task updates may run on a host thread while the
// render thread paints — the immutable state reference is published by
// `SetupChecklistController` and no paint can observe a torn snapshot.

/// <summary>
/// Setup-guide checklist overlay (issue #383): "you are 3/5 done, here is what
/// is left". The post-wizard surface — the linear
/// <see cref="Harbor.Ui.App.Onboarding.OnboardingController" /> wizard stays a
/// separate, optional flow.
/// </summary>
public sealed class SetupChecklistOverlay
{
    public const int MinWidth = 28;
    public const int MaxWidth = 64;
    public const int MinHeight = 8;
    public const int MaxHeight = 20;
    private const int Padding = 1;
    private const int Chrome = 2 + (Padding * 2);

    /// <summary>Catalogue key for the modal header (issue #434, one-component slice).</summary>
    internal const string TitleKey = "SetupGuide_Title";

    /// <summary>Catalogue key for the footer dismiss hint (issue #434).</summary>
    internal const string FooterKey = "SetupGuide_FooterHint";

    private readonly IUiStrings _strings;
    private readonly SetupChecklistController _controller;

    /// <summary>
    ///     Creates the overlay. The catalogue is injectable so a test can pin a
    ///     locale (<see cref="UiStringsCatalog" />, the #1573 seam)
    ///     without mutating <c>HARBOR_LOCALE</c> or ambient culture.
    /// </summary>
    /// <param name="strings">UI strings; null uses the shared current-locale catalogue.</param>
    /// <param name="controller">App-owned checklist controller; null creates a detached one.</param>
    public SetupChecklistOverlay(
        IUiStrings? strings = null,
        SetupChecklistController? controller = null)
    {
        _strings = strings ?? new UiStringsCatalog();
        _controller = controller ?? new SetupChecklistController();
    }

    /// <summary>App-owned checklist controller painted and forwarded by this overlay.</summary>
    public SetupChecklistController Controller => _controller;

    /// <summary>Title shown in the modal header, resolved from the shared catalogue.</summary>
    internal string Title => _strings.Get(TitleKey);

    /// <summary>Footer hint naming the dismiss key and the re-entry command.</summary>
    internal string FooterHint => _strings.Get(FooterKey);

    /// <summary>True while the checklist owns the screen.</summary>
    public bool Visible => _controller.Visible;

    /// <summary>
    /// Current checklist snapshot (never null). The controller publishes an
    /// immutable state reference, so host-side refresh is visible to the next
    /// frame without a lock.
    /// </summary>
    public SetupChecklistModel Model => _controller.Model;

    /// <summary>
    /// Publish a new snapshot. Safe from any thread — the state reference swap is
    /// atomic and the model is immutable.
    /// </summary>
    /// <param name="model">New snapshot; null resets to the empty checklist.</param>
    public void SetModel(SetupChecklistModel? model) => _controller.SetModel(model);

    /// <summary>Show the checklist over the current (or supplied) snapshot.</summary>
    /// <param name="model">Optional snapshot to publish before showing.</param>
    public void Show(SetupChecklistModel? model = null) => _controller.Show(model);

    /// <summary>Hide the checklist (the host decides whether it may re-open).</summary>
    public void Hide() => _controller.Hide();

    /// <summary>
    /// Key routing for the strictly modal checklist. <c>Esc</c>, <c>q</c>,
    /// <c>?</c> and <c>Enter</c> dismiss and consume; release events and command
    /// chords are declined here (the modal layer/host barrier still swallows
    /// them), and any other key is left to that barrier so nothing reaches the
    /// composer behind the guide. Returns false when the checklist is hidden or
    /// the key is declined/not a dismiss key.
    /// </summary>
    /// <param name="key">Decoded key event.</param>
    public bool HandleKey(in KeyEvent key)
    {
        if (!Visible || key.EventType == KeyEventType.Release)
        {
            return false;
        }

        if (key.Key == KeyCode.Escape)
        {
            Hide();
            return true;
        }

        if (key.Key == KeyCode.Char && (key.Character.Value is 'q' or '?'))
        {
            // #833: a chord is not a dismissal. The guide holds no text, so it has
            // no claim on a modified rune; the host modal barrier swallows it and
            // the guide stays up. The gate is the buffer gate (admits Shift, which
            // `?` itself carries, and refuses Ctrl/Alt/Meta).
            if (key.Modifiers.IsCommandModifier())
            {
                return false;
            }

            Hide();
            return true;
        }

        if (key.Key == KeyCode.Enter)
        {
            Hide();
            return true;
        }

        return false;
    }

    /// <summary>
    /// Single source of truth for the centered box: content-measured width
    /// clamped to <c>MinWidth..MaxWidth</c> and the viewport, height from the
    /// row count. Never escapes the viewport.
    /// </summary>
    /// <param name="viewport">Viewport the box is centered in.</param>
    public Rect ComputeBox(Rect viewport)
    {
        if (viewport.Width <= 0 || viewport.Height <= 0)
        {
            return default;
        }

        SetupChecklistModel model = Model;
        int longest = UnicodeWidth.Width(Title);
        foreach (SetupTaskState task in model.Tasks)
        {
            longest = Math.Max(longest, UnicodeWidth.Width(task.RowText));
        }

        longest = Math.Max(longest, UnicodeWidth.Width(model.ProgressText) + 4);

        int availW = Math.Max(0, viewport.Width - 2);
        int availH = Math.Max(0, viewport.Height - 2);
        int width = Math.Min(Math.Clamp(longest + Chrome, MinWidth, MaxWidth), Math.Max(1, availW));
        int rows = RowCount(model);
        int height = Math.Min(Math.Clamp(rows + 2, MinHeight, MaxHeight), Math.Max(1, availH));
        int x = viewport.X + Math.Max(0, (viewport.Width - width) / 2);
        int y = viewport.Y + Math.Max(0, (viewport.Height - height) / 2);
        return new Rect(x, y, width, height);
    }

    /// <summary>
    /// Paints the modal centered inside <paramref name="viewport" /> (typically
    /// the full screen). No-op when hidden or when the box drops below the
    /// minimums — a hidden checklist never touches the buffer.
    /// </summary>
    /// <param name="buffer">Back buffer.</param>
    /// <param name="viewport">Viewport the box is centered in.</param>
    public void Paint(ScreenBuffer buffer, Rect viewport)
    {
        Harbor.Abstractions.Extensions.Ensure.NotNull(buffer);
        if (!Visible)
        {
            return;
        }

        var box = ComputeBox(viewport);
        if (box.Width < MinWidth || box.Height < MinHeight)
        {
            return;
        }

        if (box.X >= buffer.Cols || box.Y >= buffer.Rows)
        {
            return;
        }

        OverlayBackdrop.DimOutside(buffer, viewport, box);
        PanelChrome.PaintBorderBox(buffer, box);

        SetupChecklistModel model = Model;
        int innerW = box.Width - Chrome;
        int x = box.X + 1 + Padding;
        int y = box.Y + 1;

        buffer.SetText(x, y, UnicodeTruncation.Truncate(Title, innerW, UnicodeTruncation.Ellipsis), PanelChrome.TitleStyle);
        y++;

        // Progress indicator: the shared GaugeBar primitive, labeled `done/total`
        // and filled from the same model's ratio — the ring equivalent in cells.
        GaugeBar.Paint(
            buffer,
            new Rect(x, y, innerW, 1),
            new GaugeState(model.Ratio, model.ProgressText, ShowLabel: true));
        y += 2;

        for (int i = 0; i < model.Tasks.Count && y < box.Bottom - 1; i++)
        {
            SetupTaskState task = model.Tasks[i];
            CellStyle markerStyle = task.IsDone
                ? new CellStyle(ChatPalette.Success, attrs: StyleAttr.Bold)
                : ChatPalette.Dim;
            buffer.SetText(x, y, UnicodeTruncation.Truncate(task.Marker, innerW, string.Empty), markerStyle);
            buffer.SetText(x + 2, y, UnicodeTruncation.Truncate(task.Label, Math.Max(0, innerW - 2), UnicodeTruncation.Ellipsis), new CellStyle(ChatPalette.Text));
            y++;
        }

        if (y + 1 < box.Bottom)
        {
            buffer.SetText(x, box.Bottom - 2, UnicodeTruncation.Truncate(FooterHint, innerW, UnicodeTruncation.Ellipsis), ChatPalette.Dim);
        }
    }

    /// <summary>Total content rows: title, gauge, one blank, tasks, footer.</summary>
    private static int RowCount(SetupChecklistModel model) => 3 + model.Tasks.Count + 1;
}
