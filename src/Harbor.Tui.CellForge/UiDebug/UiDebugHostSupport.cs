using Harbor.Abstractions.Events;
using Harbor.Tui.CellForge.Input;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Rendering;

using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.DesignSystem;
using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Generic.Widgets;
using Harbor.Tui.CellForge.Mascot;
using Harbor.Tui.CellForge.Panels;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Raster;
using Harbor.Tui.CellForge.Raster.Welcome;
using Harbor.Tui.CellForge.Streaming;
using Harbor.Tui.CellForge.Welcome;
using Harbor.Ui.Framework.Panels;
using Harbor.Ui.Framework.Rendering.Input;
using Harbor.Ui.Framework.Rendering.Widgets;
using Harbor.Ui.Framework.Services;
using Harbor.Ui.Framework.State;
using EngineCells = Harbor.Tui.CellForge.Rendering;
namespace Harbor.Tui.CellForge.UiDebug;

/// <summary>Deterministic runtime clock for headless UI debug scenarios.</summary>
internal sealed class UiDebugClock : TimeProvider
{
    private long _elapsedMs;

    public long NowMs { get; private set; }

    public override long TimestampFrequency => 1_000;

    public override long GetTimestamp() => _elapsedMs;

    public override DateTimeOffset GetUtcNow() =>
        DateTimeOffset.UnixEpoch.AddMilliseconds(_elapsedMs);

    public DateTimeOffset Now => DateTimeOffset.UnixEpoch.AddMilliseconds(NowMs);

    public void SetInitial(long milliseconds)
    {
        if (milliseconds > 0)
        {
            NowMs = milliseconds;
            _elapsedMs += milliseconds;
        }
    }

    public void Advance(long milliseconds)
    {
        if (milliseconds > 0)
        {
            NowMs += milliseconds;
            _elapsedMs += milliseconds;
        }
    }

    public void AdvanceProviderOnly(long milliseconds)
    {
        if (milliseconds > 0)
        {
            _elapsedMs += milliseconds;
        }
    }
}

internal sealed class TeeTerminalBackend(
    DebugRecordingBackend debug,
    ISyncTerminalBackend live) : ISyncTerminalBackend
{
    public ValueTask WriteAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken = default)
    {
        debug.Write(bytes.Span);
        return live.WriteAsync(bytes, cancellationToken);
    }

    public void Write(ReadOnlySpan<byte> bytes)
    {
        debug.Write(bytes);
        live.Write(bytes);
    }
}

internal sealed class DebugRecordingBackend : ISyncTerminalBackend
{
    public int Writes { get; private set; }

    public long TotalBytes { get; private set; }

    public ValueTask WriteAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken = default)
    {
        Writes++;
        TotalBytes += bytes.Length;
        return ValueTask.CompletedTask;
    }

    public void Write(ReadOnlySpan<byte> bytes)
    {
        Writes++;
        TotalBytes += bytes.Length;
    }
}

internal sealed class NullDebugEventBus : IEventBus
{
    public Task PublishAsync(AgentEvent @event, CancellationToken ct = default) =>
        Task.CompletedTask;

    public IDisposable Subscribe(Func<AgentEvent, CancellationToken, ValueTask> handler) =>
        NoopDisposable.Instance;

    public IDisposable Subscribe<TEvent>(Func<TEvent, CancellationToken, ValueTask> handler)
        where TEvent : AgentEvent => NoopDisposable.Instance;

    public IReadOnlyList<AgentEvent> GetScrollback(int maxEvents) => Array.Empty<AgentEvent>();

    private sealed class NoopDisposable : IDisposable
    {
        public static readonly NoopDisposable Instance = new();

        public void Dispose()
        {
        }
    }
}

internal sealed class DebugPaletteLayer : IOverlayLayer
{
    public const string LayerId = "palette";
    private readonly CommandPaletteView _palette;

    public DebugPaletteLayer(CommandPaletteView palette)
    {
        _palette = palette;
    }

    public string Id => LayerId;

    public Rect Bounds { get; private set; }

    public bool Visible => _palette.Model.Visible && Bounds.Width > 0 && Bounds.Height > 0;

    public bool Opaque => true;

    public bool HitTransparent => false;

    public bool IsModal => true;

    public void Sync(Rect viewport)
    {
        int cols = viewport.Width;
        int rows = viewport.Height;
        if (!_palette.Model.Visible || cols <= 0 || rows <= 0)
        {
            Bounds = default;
            return;
        }

        int maxWidth = Math.Min(Math.Max(1, cols), Math.Max(8, cols - 8));
        int width = Math.Min(_palette.FitWidth(maxWidth), Math.Max(1, cols));
        int height = Math.Min(_palette.PreferredHeight, Math.Max(5, rows - 4));
        height = Math.Min(height, Math.Max(1, rows));
        int x = viewport.X + Math.Max(0, (cols - width) / 2);
        int y = viewport.Y + Math.Max(0, (rows - height) / 3);
        Bounds = new Rect(x, y, Math.Min(width, cols), Math.Min(height, rows));
    }

    public bool OnKey(in KeyEvent key) => _palette.HandleKey(key);

    public void Paint(ScreenBuffer buffer, Rect clip)
    {
        if (!Visible)
        {
            return;
        }

        Rect box = Bounds.Intersect(clip);
        if (box.Width <= 0 || box.Height <= 0)
        {
            return;
        }

        _palette.Paint(buffer, Bounds);
    }
}
