using Harbor.Ui.Framework.Rendering;

namespace Harbor.Tui.CellForge.UiDebug;

/// <summary>
///     Deterministic debug sink over the real <see cref="InlineImageLayer" />:
///     records the raw PNG bytes handed to <see cref="IInlineImageSink.TryEncode" />
///     and the cell rects passed to <see cref="IInlineImageSink.Place" /> so the
///     headless snapshot can composite Kitty placements into PNG screenshots.
/// </summary>
internal sealed class UiDebugInlineImageSink : IInlineImageSink
{
    private readonly IInlineImageSink _inner;
    private readonly List<EncodedPng> _encoded = [];
    private readonly List<UiDebugKittyImage> _placements = [];

    public UiDebugInlineImageSink(IInlineImageSink inner)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
    }

    public bool Enabled => _inner.Enabled;

    public bool TryEncode(string name, string mimeType, ReadOnlySpan<byte> data, int cols, int rows, out byte[]? payload) =>
        TryEncode(name, mimeType, data, cols, rows, 0, out payload);

    public bool TryEncode(
        string name,
        string mimeType,
        ReadOnlySpan<byte> data,
        int cols,
        int rows,
        int zIndex,
        out byte[]? payload)
    {
        bool ok = _inner.TryEncode(name, mimeType, data, cols, rows, zIndex, out payload);
        if (ok && payload is { Length: > 0 })
        {
            Remember(payload, data.ToArray());
        }

        return ok;
    }

    public Rect ClipToFrame(Rect cellRect) => _inner.ClipToFrame(cellRect);

    public void Place(Rect cellRect, ReadOnlyMemory<byte> payload) => Place(cellRect, payload, 0);

    public void Place(Rect cellRect, ReadOnlyMemory<byte> payload, int zIndex)
    {
        _inner.Place(cellRect, payload, zIndex);
        if (cellRect.Width <= 0 || cellRect.Height <= 0 || !TryFindPng(payload, out byte[]? png) || png is null)
        {
            return;
        }

        _placements.Add(new UiDebugKittyImage(
            cellRect.X,
            cellRect.Y,
            cellRect.Width,
            cellRect.Height,
            Convert.ToBase64String(png),
            zIndex));
    }

    public void ResetFrame() => _placements.Clear();

    public IReadOnlyList<UiDebugKittyImage> Capture()
    {
        if (_placements.Count == 0)
        {
            return Array.Empty<UiDebugKittyImage>();
        }

        UiDebugKittyImage[] copy = _placements.ToArray();
        Array.Sort(copy, static (left, right) => left.Z.CompareTo(right.Z));
        return copy;
    }

    private void Remember(byte[] payload, byte[] png)
    {
        for (int i = 0; i < _encoded.Count; i++)
        {
            if (ReferenceEquals(_encoded[i].Payload, payload))
            {
                _encoded[i] = new EncodedPng(payload, png);
                return;
            }
        }

        if (_encoded.Count >= 128)
        {
            _encoded.RemoveAt(0);
        }

        _encoded.Add(new EncodedPng(payload, png));
    }

    private bool TryFindPng(ReadOnlyMemory<byte> payload, out byte[]? png)
    {
        for (int i = 0; i < _encoded.Count; i++)
        {
            EncodedPng entry = _encoded[i];
            if (entry.Payload.Length == payload.Length
                && payload.Span.SequenceEqual(entry.Payload))
            {
                png = entry.Png;
                return true;
            }
        }

        png = null;
        return false;
    }

    private sealed record EncodedPng(byte[] Payload, byte[] Png);
}
