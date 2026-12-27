namespace Harbor.Tui.CellForge.Rendering;

using System.Buffers;
using Harbor.Ui.Framework.Rendering;
using Ensure = Harbor.Abstractions.Extensions.Ensure;
using Harbor.Ui.Framework.Rendering.Protocol;

// #436: this adapter straddles the engine/host boundary inside the engine's
// namespace, so bare cell/screen names resolve to the engine's verbatim
// ports. The portable protocol (ICellDiffEncoder/RowHashDiffEncoder) speaks
// the Rendering vocabulary, while DiffEngine.Front is engine-typed — both
// sides are pinned explicitly (EngineCells vs UIR) and the front crosses
// the boundary through a field-for-field snapshot (the reverse of
// ScreenSession.CopyPaintToBack; both cell structs share the 16-byte
// layout, so every field round-trips).
//
// #1519: the crossing is now a PORT rather than a pair of concrete types.
// The copy loop below reads the frame through IFrameSource (the narrow
// contract in the shared rendering layer) and knows nothing about the
// engine's buffer: the engine side answers in the Rendering vocabulary
// (EngineFrameSource), so the translation lives in one place and the
// diff-directive table is spelled out member by member instead of being
// carried across by a numeric cast. The snapshot semantics are unchanged:
// a cell-for-cell copy, then InvalidateAll.
using EngineCells = Harbor.Tui.CellForge.Rendering;
using UIR = Harbor.Ui.Framework.Rendering;

/// <summary>
///     CellForge-side factory for the portable cell-diff protocol
///     (renderer-unification sprint Phase 6.2). The single
///     <see cref="ICellDiffEncoder" /> implementation is
///     <see cref="RowHashDiffEncoder" /> — this factory only binds it to a
///     <see cref="DiffEngine" />'s already-shown front buffer for the
///     engine-linked mode, without touching the ANSI path: the
///     <see cref="DiffEngine"/> SGR automaton stays untouched (hard rule 5);
///     the encoder reads the engine's front through its public surface and
///     encodes the delta against it.
/// </summary>
/// <remarks>
///     <para>
///         Engine-linked mode (recommended for CellForge consumers): after
///         each <see cref="DiffEngine.Flush"/>, the engine's front equals the
///         frame the terminal received. Encoding
///         <c>engine front → next frame</c> therefore yields exactly the
///         batch a parallel differential consumer needs to stay in sync with
///         what the ANSI path painted — e.g. SpectreTui panels, Blazor DOM
///         mirrors, or a remote-process renderer.
///     </para>
/// </remarks>
public static class CellForgeDiffEncoder
{
    /// <summary>Standalone encoder — callers supply both frames.</summary>
    public static ICellDiffEncoder Create() => new RowHashDiffEncoder();

    // Static helper runs on the frame path: EngineLinkedEncoder retains both
    // its snapshot ScreenBuffer and its portable encoder's staging array
    // across EncodeCellForge calls (amortized, see its remarks), so a fresh
    // instance per flush re-allocates and re-copies the whole field every
    // frame. Reused per thread — Encode mutates staging and the snapshot,
    // hence ThreadStatic, not shared. The encoder is bound to one engine, so
    // a call with a different engine replaces it.
    [ThreadStatic]
    private static EngineLinkedEncoder? _cachedLinkedEncoder;

    /// <summary>
    ///     Engine-linked encoder — diffs against the engine's current front
    ///     buffer (the last frame it flushed).
    /// </summary>
    public static EngineLinkedEncoder CreateEngineLinked(DiffEngine engine) =>
        new(engine ?? throw new ArgumentNullException(nameof(engine)));

    /// <summary>
    ///     Encodes the delta from <paramref name="engine"/>'s front buffer
    ///     (the last frame the ANSI path flushed) to <paramref name="next"/>.
    ///     This is a thin wrapper over <see cref="EngineLinkedEncoder"/>: the
    ///     front crosses into the Rendering vocabulary through the narrow
    ///     frame-source port, and the linked encoder retains its snapshot
    ///     buffer between calls so the steady-state path allocates nothing.
    /// </summary>
    public static CellDiffBatch EncodeFromEngineFront(
        EngineCells.DiffEngine engine,
        UIR.ScreenBuffer next,
        IReadOnlyList<UIR.Rect>? hints,
        long sequence)
    {
        Ensure.NotNull(engine);
        Ensure.NotNull(next);
        if (_cachedLinkedEncoder is null || !ReferenceEquals(_cachedLinkedEncoder.Engine, engine))
        {
            _cachedLinkedEncoder = new EngineLinkedEncoder(engine);
        }

        return _cachedLinkedEncoder.EncodeCellForge(next, hints, sequence);
    }

    private static void CopyFrameToRendering(IFrameSource src, UIR.ScreenBuffer dst)
    {
        for (int y = 0; y < src.Rows; y++)
        {
            for (int x = 0; x < src.Cols; x++)
            {
                FrameCell cell = src.Get(x, y);
                dst.At(x, y) = cell.Cell;
                // R1 steal: the directive crosses with the cell, translated
                // member by member on the engine side (EngineFrameSource).
                // Copied per cell (not just when non-None): the snapshot
                // buffer is retained across calls and a stale Skip would hide
                // the next frame.
                dst.SetDiffOption(x, y, cell.DiffOption, cell.ForcedWidth);
            }
        }

        dst.InvalidateAll();
    }

    /// <summary>
    ///     <see cref="ICellDiffEncoder" /> bound to a <see cref="DiffEngine" />'s
    ///     front buffer. <see cref="EncodeCellForge" /> diffs the engine's
    ///     last-flushed frame against <c>next</c>; <see cref="Encode" /> is the
    ///     plain explicit-pair contract (delegated to the shared portable
    ///     encoder).
    /// </summary>
    public sealed class EngineLinkedEncoder : ICellDiffEncoder
    {
        private readonly EngineCells.DiffEngine _engine;
        private readonly RowHashDiffEncoder _portable = new();
        private UIR.ScreenBuffer _snapshot = new(0, 0);

        public EngineLinkedEncoder(EngineCells.DiffEngine engine) =>
            _engine = engine ?? throw new ArgumentNullException(nameof(engine));

        // The helper caches one of these per thread; it must know which engine
        // the instance is bound to so a different engine replaces the cache.
        internal EngineCells.DiffEngine Engine => _engine;

        /// <inheritdoc />
        public CellDiffBatch Encode(
            UIR.ScreenBuffer prev,
            UIR.ScreenBuffer next,
            IReadOnlyList<UIR.Rect>? hints,
            long sequence)
        {
            return _portable.Encode(prev, next, hints, sequence);
        }

        /// <summary>
        ///     Encodes the delta from the linked engine's front buffer (the last
        ///     frame the ANSI path flushed) to <paramref name="next"/>. The
        ///     snapshot buffer is retained across calls and only regrown, so
        ///     the steady-state cost is the copy itself, never an allocation.
        /// </summary>
        public CellDiffBatch EncodeCellForge(
            UIR.ScreenBuffer next,
            IReadOnlyList<UIR.Rect>? hints,
            long sequence)
        {
            Ensure.NotNull(next);
            SyncSnapshot();
            return _portable.Encode(_snapshot, next, hints, sequence);
        }

        private void SyncSnapshot()
        {
            var front = new EngineFrameSource(_engine.Front);
            if (_snapshot.Cols != front.Cols || _snapshot.Rows != front.Rows)
            {
                _snapshot = new UIR.ScreenBuffer(front.Cols, front.Rows);
            }

            CopyFrameToRendering(front, _snapshot);
        }
    }
}
