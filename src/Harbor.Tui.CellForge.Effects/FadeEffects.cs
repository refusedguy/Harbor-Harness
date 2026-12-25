using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Effects;

/// <summary>Fades cells from full opacity to a target alpha.</summary>
public sealed class FadeTo : Effect
{
    private readonly EffectTimer _timer;
    private readonly float _target;

    public FadeTo(float targetAlpha, float durationMs = 300f, Ease ease = Ease.Linear, CellFilter filter = default)
        : base(default, filter)
    {
        _target = Math.Clamp(targetAlpha, 0f, 1f);
        _timer = new EffectTimer(durationMs, ease);
    }

    public float TargetAlpha => _target;
    public EffectTimer Timer => _timer;
    public override bool Done => _timer.Done;

    public override void Process(float deltaMs, ScreenBuffer buffer, Rect area)
    {
        _timer.Process(deltaMs);
        float t = Reversed ? 1f - _timer.Alpha : _timer.Alpha;
        float from = Reversed ? _target : 1f;
        float to = Reversed ? 1f : _target;
        float opacity = Math.Clamp((from + ((to - from) * t)) * Alpha, 0f, 1f);
        FadeOps.Apply(buffer, area, Filter, opacity);
    }

    public override void Reset() => _timer.Reset();
}

/// <summary>Fades cells from a starting alpha to full opacity.</summary>
public sealed class FadeFrom : Effect
{
    private readonly EffectTimer _timer;
    private readonly float _start;
    private Cell[]? _snapshot;

    public FadeFrom(float startAlpha, float durationMs = 300f, Ease ease = Ease.Linear, CellFilter filter = default)
        : base(default, filter)
    {
        _start = Math.Clamp(startAlpha, 0f, 1f);
        _timer = new EffectTimer(durationMs, ease);
    }

    public float StartAlpha => _start;
    public EffectTimer Timer => _timer;
    public override bool Done => _timer.Done;

    public override void Process(float deltaMs, ScreenBuffer buffer, Rect area)
    {
        _timer.Process(deltaMs);
        float t = Reversed ? 1f - _timer.Alpha : _timer.Alpha;
        float opacity = Math.Clamp((_start + ((1f - _start) * t)) * Alpha, 0f, 1f);
        Rect clipped = FadeOps.Clip(buffer, area);
        if (_snapshot is null)
        {
            _snapshot = FadeOps.EnsureSnapshot(buffer, clipped, ref _snapshot);
        }

        Cell[] snapshot = _snapshot;
        FadeOps.ApplyFromSnapshot(buffer, clipped, Filter, snapshot, opacity);
    }

    public override void Reset()
    {
        _timer.Reset();
        _snapshot = null;
    }
}

/// <summary>Fades cell foregrounds toward a target color.</summary>
public sealed class FadeToFg : Effect
{
    private readonly EffectTimer _timer;
    private readonly PackedColor _target;

    public FadeToFg(uint fgColor, float durationMs = 300f, Ease ease = Ease.Linear, CellFilter filter = default)
        : base(default, filter)
    {
        _target = PackedColor.FromRaw(fgColor);
        _timer = new EffectTimer(durationMs, ease);
    }

    public EffectTimer Timer => _timer;
    public override bool Done => _timer.Done;

    public override void Process(float deltaMs, ScreenBuffer buffer, Rect area)
    {
        _timer.Process(deltaMs);
        float t = Reversed ? 1f - _timer.Alpha : _timer.Alpha;
        FadeOps.ApplyFg(buffer, area, Filter, _target, t);
    }

    public override void Reset() => _timer.Reset();
}

/// <summary>Fades cell foregrounds from a starting color back to their painted color.</summary>
public sealed class FadeFromFg : Effect
{
    private readonly EffectTimer _timer;
    private readonly PackedColor _start;
    private Cell[]? _snapshot;

    public FadeFromFg(uint fgColor, float durationMs = 300f, Ease ease = Ease.Linear, CellFilter filter = default)
        : base(default, filter)
    {
        _start = PackedColor.FromRaw(fgColor);
        _timer = new EffectTimer(durationMs, ease);
    }

    public EffectTimer Timer => _timer;
    public override bool Done => _timer.Done;

    public override void Process(float deltaMs, ScreenBuffer buffer, Rect area)
    {
        _timer.Process(deltaMs);
        float t = Reversed ? 1f - _timer.Alpha : _timer.Alpha;
        Rect clipped = FadeOps.Clip(buffer, area);
        if (_snapshot is null)
        {
            _snapshot = FadeOps.EnsureSnapshot(buffer, clipped, ref _snapshot);
        }

        Cell[] snapshot = _snapshot;
        FadeOps.ApplyFgFromSnapshot(buffer, clipped, Filter, snapshot, _start, 1f - t);
    }

    public override void Reset()
    {
        _timer.Reset();
        _snapshot = null;
    }
}
