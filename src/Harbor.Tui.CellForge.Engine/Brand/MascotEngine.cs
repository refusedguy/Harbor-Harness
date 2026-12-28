using System;

namespace Harbor.Tui.CellForge.Brand;

/// <summary>
/// Stateful mascot engine facade: procedural SDF rendering, fixed-rate tick
/// pacing, paused/reduced-motion behavior, micro-physics particles, boop
/// squash-and-stretch, pointer look follow and the Deal With It easter egg.
/// Every steady-state call is allocation-free.
/// </summary>
public sealed class MascotEngine
{
    /// <summary>Fixed animation cadence (~11.8 FPS).</summary>
    public const long TickIntervalMs = 85;

    /// <summary>Deal With It glasses duration in milliseconds.</summary>
    public const long DealWithItDurationMs = 3000;

    /// <summary>Deal With It slide-in duration in milliseconds.</summary>
    public const long GlassesSlideMs = 200;

    /// <summary>Window for five rapid clicks to trigger Deal With It.</summary>
    public const long FastClickWindowMs = 1800;

    /// <summary>Number of rapid clicks that triggers Deal With It.</summary>
    public const int FastClickCount = 5;

    private const float FixedStepSeconds = 0.085f;
    private const int MaxCatchUpSteps = 3;
    private const float BoopStiffness = 180f;
    private const float BoopDamping = 12f;
    private const float BoopImpulse = 4.5f;

    /// <summary>Number of deterministic idle micro scenes.</summary>
    public const int IdleMicroSceneCount = 4;

    private static readonly float[] IdleMicroSceneDurations = [18f, 22f, 16f, 24f];

    private readonly MascotSdfRenderer _renderer;
    private readonly MascotParticleSystem _particles = new();
    private readonly long[] _clickTimes = new long[FastClickCount];

    private MascotCandidateId _candidate;
    private MascotVisualState _state;
    private MascotSdfModel? _customModel;
    private MascotArtStyle _artStyle;
    private bool _reducedMotion;
    private bool _focused = true;
    private bool _hasFrame;
    private bool _dirty = true;
    private long _lastTickMs;
    private long _renderNowMs;
    private float _simTimeMs;
    private float _lookX;
    private float _lookY;
    private float _boopPosition;
    private float _boopVelocity;
    private int _activeSubagents;
    private int _activeTools;
    private float _cacheHitRatio;
    private long _glassesStartMs = long.MinValue;
    private long _glassesUntilMs = long.MinValue;
    private bool _wasGlassesActive;
    private int _clickCursor;
    private int _clickSamples;
    private int _ambientTick;
    private bool _suppressCellMicroTags;
    private bool _hideWater;
    private bool _suppressParticles;

    /// <summary>Creates a mascot engine with sensible defaults for the 28x9 panel rect.</summary>
    public MascotEngine(
        MascotCandidateId candidate = MascotCandidateId.Portopus,
        int cols = MascotSdfRenderer.DefaultCols,
        int rows = MascotSdfRenderer.DefaultRows,
        MascotColorMode colorMode = MascotColorMode.TrueColor,
        bool reducedMotion = false,
        MascotArtStyle artStyle = MascotArtStyles.Default)
    {
        _candidate = candidate;
        _state = MascotVisualState.Idle;
        _reducedMotion = reducedMotion;
        _artStyle = artStyle;
        _renderer = new MascotSdfRenderer(cols, rows, colorMode);
    }

    /// <summary>
    /// Creates an engine from an injectable environment lookup: honors
    /// <c>HARBOR_REDUCED_MOTION</c> and the TERM/COLORTERM/NO_COLOR color fallback.
    /// </summary>
    public static MascotEngine CreateFromEnvironment(
        MascotCandidateId candidate = MascotCandidateId.Portopus,
        int cols = MascotSdfRenderer.DefaultCols,
        int rows = MascotSdfRenderer.DefaultRows,
        Func<string, string?>? lookup = null,
        MascotArtStyle? artStyle = null) =>
        new(
            candidate,
            cols,
            rows,
            MascotEnvironment.DetectColorMode(lookup),
            MascotEnvironment.ResolveReducedMotion(lookup),
            artStyle ?? MascotEnvironment.ResolveArtStyle(lookup));

    /// <summary>Selected built-in candidate.</summary>
    public MascotCandidateId Candidate
    {
        get => _candidate;
        set
        {
            if (_candidate != value)
            {
                _candidate = value;
                _dirty = true;
            }
        }
    }

    /// <summary>Optional bounded custom SDF model; null uses the built-in candidate scenes.</summary>
    public MascotSdfModel? CustomModel
    {
        get => _customModel;
        set
        {
            if (!ReferenceEquals(_customModel, value))
            {
                _customModel = value;
                _dirty = true;
            }
        }
    }

    /// <summary>Sets or clears the custom SDF model rendered by this engine.</summary>
    public void SetCustomModel(MascotSdfModel? model) => CustomModel = model;

    /// <summary>Art-direction profile used for cel shading, dithering, foil and outline.</summary>
    public MascotArtStyle ArtStyle
    {
        get => _artStyle;
        set
        {
            if (_artStyle != value)
            {
                _artStyle = value;
                _dirty = true;
            }
        }
    }

    /// <summary>Figure bounds and normalized centroid of the last rendered frame.</summary>
    public MascotFrameInfo FrameInfo => _renderer.FrameInfo;

    /// <summary>Deterministic idle micro scene index in 0..3 for the current simulation time.</summary>
    public int IdleMicroScene => _reducedMotion ? 0 : ResolveIdleMicroScene(_simTimeMs * 0.001f);

    /// <summary>Maps a simulation timestamp in seconds to a deterministic idle micro scene.</summary>
    internal static int ResolveIdleMicroScene(float timeSeconds)
    {
        if (timeSeconds <= 0f || float.IsNaN(timeSeconds))
        {
            return 0;
        }

        float total = 0f;
        for (int i = 0; i < IdleMicroSceneDurations.Length; i++)
        {
            total += IdleMicroSceneDurations[i];
        }

        float t = timeSeconds % total;
        for (int i = 0; i < IdleMicroSceneDurations.Length; i++)
        {
            if (t < IdleMicroSceneDurations[i])
            {
                return i;
            }

            t -= IdleMicroSceneDurations[i];
        }

        return 0;
    }

    /// <summary>Current host-driven visual state.</summary>
    public MascotVisualState State
    {
        get => _state;
        set
        {
            if (_state != value)
            {
                _state = value;
                _dirty = true;
            }
        }
    }

    /// <summary>Color capability for the rendered cells.</summary>
    public MascotColorMode ColorMode
    {
        get => _renderer.ColorMode;
        set
        {
            if (_renderer.ColorMode != value)
            {
                _renderer.ColorMode = value;
                _dirty = true;
            }
        }
    }

    /// <summary>When true, render a single static 3D frame and never tick animation.</summary>
    public bool ReducedMotion => _reducedMotion;

    /// <summary>When true, omit the engine-owned water strip (Welcome paints its own wide wave).</summary>
    public bool HideWater
    {
        get => _hideWater;
        set
        {
            if (_hideWater != value)
            {
                _hideWater = value;
                _renderer.HideWater = value;
                _dirty = true;
            }
        }
    }

    /// <summary>When true, omit ambient bubbles, sparks and sonar particles.</summary>
    public bool SuppressParticles
    {
        get => _suppressParticles;
        set
        {
            if (_suppressParticles != value)
            {
                _suppressParticles = value;
                _dirty = true;
            }
        }
    }

    /// <summary>Current output width in cells.</summary>
    public int Cols => _renderer.Cols;

    /// <summary>Current output height in cells.</summary>
    public int Rows => _renderer.Rows;

    /// <summary>True after at least one frame has been rendered.</summary>
    public bool HasFrame => _hasFrame;

    /// <summary>True when ticking is paused because focus is lost or the state is Sleep.</summary>
    public bool Paused => !_focused || _state == MascotVisualState.Sleep;

    /// <summary>Last rendered cells, contiguous row-major <see cref="Cols" /> x <see cref="Rows" />.</summary>
    public ReadOnlySpan<MascotCell> Cells => _renderer.Cells;

    /// <summary>Hash of the last rendered cell grid.</summary>
    public ulong FrameHash => _renderer.FrameHash;

    /// <summary>Normalized pointer/input look target X in [-1, 1].</summary>
    public float LookX => _lookX;

    /// <summary>Normalized pointer/input look target Y in [-1, 1].</summary>
    public float LookY => _lookY;

    /// <summary>Current boop squash spring displacement.</summary>
    public float Squash => _boopPosition;

    /// <summary>Active particle slots.</summary>
    public int ParticleCount => _particles.Count;

    /// <summary>Active subagent orbiter particles.</summary>
    public int OrbiterCount => _particles.OrbiterCount;

    /// <summary>Requested active subagent count (clamped to max orbiters).</summary>
    public int ActiveSubagents => _activeSubagents;

    /// <summary>Requested active tool count.</summary>
    public int ActiveTools => _activeTools;

    /// <summary>Cache hit ratio in [0, 1].</summary>
    public float CacheHitRatio => _cacheHitRatio;

    /// <summary>Resizes the canvas; fixed backing arrays never allocate again.</summary>
    public void Resize(int cols, int rows)
    {
        _renderer.Resize(cols, rows);
        _dirty = true;
    }

    /// <summary>Turns reduced motion on or off and clears transient motion when enabling it.</summary>
    public void SetReducedMotion(bool reduced)
    {
        if (_reducedMotion == reduced)
        {
            return;
        }

        _reducedMotion = reduced;
        if (reduced)
        {
            _boopPosition = 0f;
            _boopVelocity = 0f;
            _particles.Clear();
        }

        _dirty = true;
    }

    /// <summary>Sets whether the window/input has focus. Unfocused updates pause animation.</summary>
    public void SetFocused(bool focused) => _focused = focused;

    /// <summary>Follows a normalized pointer position in [-1, 1] with eyes/head.</summary>
    public void SetPointerLook(float normalizedX, float normalizedY)
    {
        _lookX = Math.Clamp(normalizedX, -1f, 1f);
        _lookY = Math.Clamp(normalizedY, -1f, 1f);
        _dirty = true;
    }

    /// <summary>Syncs orbiters to the number of active subagents.</summary>
    public void SetActiveSubagents(int count)
    {
        int clamped = Math.Clamp(count, 0, MascotParticleSystem.MaxOrbiters);
        if (_activeSubagents == clamped)
        {
            return;
        }

        _activeSubagents = clamped;
        _particles.SetActiveSubagents(clamped);
        _dirty = true;
    }

    /// <summary>Sets active tool count; Portopus tentacles react to it.</summary>
    public void SetActiveTools(int count)
    {
        int clamped = Math.Clamp(count, 0, 6);
        if (_activeTools == clamped)
        {
            return;
        }

        _activeTools = clamped;
        _dirty = true;
    }

    /// <summary>Sets cache hit ratio in [0, 1]; above 0.85 promotes the rim to emerald.</summary>
    public void SetCacheHitRatio(float ratio)
    {
        float clamped = Math.Clamp(ratio, 0f, 1f);
        if (_cacheHitRatio == clamped)
        {
            return;
        }

        _cacheHitRatio = clamped;
        _dirty = true;
    }

    /// <summary>Marks the frame dirty so the next tick re-renders even while paused.</summary>
    public void Invalidate() => _dirty = true;

    /// <summary>Sets deterministic simulation time in seconds (for headless captures and micro-scenes).</summary>
    public void Seek(float timeSeconds)
    {
        float safe = float.IsNaN(timeSeconds) || timeSeconds < 0f ? 0f : timeSeconds;
        _simTimeMs = safe * 1000f;
        _dirty = true;
    }

    /// <summary>True while the Deal With It glasses easter egg is active.</summary>
    public bool IsDealWithItActive(long nowMs) =>
        _glassesUntilMs > _glassesStartMs && nowMs >= _glassesStartMs && nowMs < _glassesUntilMs;

    /// <summary>
    /// Advances the engine to <paramref name="nowMs" />. Returns true only when
    /// the rendered frame actually changed. Pauses off-focus/Sleep, caches
    /// unchanged frames, and never animates under reduced motion.
    /// </summary>
    public bool Tick(long nowMs, bool focused)
    {
        _focused = focused;
        SyncGlassesTransient(nowMs);
        _particles.SyncMicroTags(_state, MascotMicroTags.CachePercent(_cacheHitRatio));
        bool paused = !_focused || _state == MascotVisualState.Sleep || _reducedMotion;

        if (!_hasFrame)
        {
            _renderNowMs = nowMs;
            _lastTickMs = nowMs;
            return RenderCurrent();
        }

        if (_dirty)
        {
            _renderNowMs = nowMs;
            _lastTickMs = nowMs;
            return RenderCurrent();
        }

        if (paused)
        {
            _lastTickMs = nowMs;
            return false;
        }

        long elapsed = nowMs - _lastTickMs;
        if (elapsed < TickIntervalMs)
        {
            return false;
        }

        int steps = (int)(elapsed / TickIntervalMs);
        if (steps > MaxCatchUpSteps)
        {
            steps = MaxCatchUpSteps;
            _lastTickMs = nowMs;
        }
        else
        {
            _lastTickMs += (long)steps * TickIntervalMs;
        }

        for (int i = 0; i < steps; i++)
        {
            AdvanceSimulation(FixedStepSeconds);
        }

        _renderNowMs = nowMs;
        return RenderCurrent();
    }

    /// <summary>Handles a click in local cell coordinates. Returns true when the mascot was hit.</summary>
    public bool HandleClick(float localX, float localY, long nowMs)
    {
        if (localX < 0f || localX > Cols || localY < 0f || localY > Rows)
        {
            return false;
        }

        float nx = ((localX / Cols) * 2f) - 1f;
        float ny = 1f - ((localY / Rows) * 2f);
        const float rx = 0.62f;
        const float ry = 0.58f;
        if (((nx * nx) / (rx * rx)) + ((ny * ny) / (ry * ry)) > 1f)
        {
            return false;
        }

        TriggerBoopEffect();
        RecordClick(nowMs);
        return true;
    }

    /// <summary>Handles the <c>/boop</c> command: boop burst plus Deal With It glasses for 3s.</summary>
    public void BoopCommand(long nowMs)
    {
        TriggerBoopEffect();
        TriggerDealWithIt(nowMs);
        SyncGlassesTransient(nowMs);
    }

    /// <summary>Arms the Deal With It glasses for <see cref="DealWithItDurationMs" />.</summary>
    public void TriggerDealWithIt(long nowMs)
    {
        _glassesStartMs = nowMs;
        _glassesUntilMs = nowMs + DealWithItDurationMs;
        _dirty = true;
    }

    /// <summary>Writes the fixed 8-cell footer fallback row without allocating.</summary>
    public int WriteFooter(Span<char> destination)
    {
        bool ascii = _renderer.ColorMode == MascotColorMode.Ascii;
        return MascotCandidates.WriteFooter(destination, _candidate, _state, ascii);
    }

    /// <summary>Returns the cached fixed 8-cell footer glyph string.</summary>
    public string FooterGlyph()
    {
        return _renderer.ColorMode == MascotColorMode.Ascii
            ? MascotCandidates.FooterAsciiGlyph(_candidate, _state)
            : MascotCandidates.FooterGlyph(_candidate, _state);
    }

    private void TriggerBoopEffect()
    {
        if (_reducedMotion)
        {
            return;
        }

        _boopVelocity += BoopImpulse;
        _particles.BoopBurst();
        _dirty = true;
    }

    private void RecordClick(long nowMs)
    {
        _clickTimes[_clickCursor] = nowMs;
        _clickCursor = (_clickCursor + 1) % FastClickCount;
        if (_clickSamples < FastClickCount)
        {
            _clickSamples++;
        }

        if (_clickSamples < FastClickCount)
        {
            return;
        }

        long oldest = _clickTimes[0];
        for (int i = 1; i < FastClickCount; i++)
        {
            if (_clickTimes[i] < oldest)
            {
                oldest = _clickTimes[i];
            }
        }

        if (nowMs - oldest <= FastClickWindowMs)
        {
            TriggerDealWithIt(nowMs);
            _clickSamples = 0;
            _clickCursor = 0;
        }
    }

    private void SyncGlassesTransient(long nowMs)
    {
        bool active = IsDealWithItActive(nowMs);
        if (active != _wasGlassesActive)
        {
            _wasGlassesActive = active;
            _dirty = true;
        }
    }

    private void AdvanceSimulation(float dt)
    {
        _simTimeMs += dt * 1000f;
        _ambientTick++;

        for (int i = 0; i < 4; i++)
        {
            float subStep = dt * 0.25f;
            float acceleration = (-BoopStiffness * _boopPosition) - (BoopDamping * _boopVelocity);
            _boopVelocity += acceleration * subStep;
            _boopPosition += _boopVelocity * subStep;
        }

        if (MathF.Abs(_boopPosition) < 0.0005f && MathF.Abs(_boopVelocity) < 0.001f)
        {
            _boopPosition = 0f;
            _boopVelocity = 0f;
        }

        if (!_suppressParticles)
        {
            _particles.Update(dt);

            if (MascotVisualStateInfo.IsAlert(_state))
            {
                if (_state == MascotVisualState.Reconnecting && (_ambientTick % 14) == 0)
                {
                    _particles.SpawnSonarPulse();
                }

                if ((_state == MascotVisualState.Error ? (_ambientTick % 3) : (_ambientTick % 4)) == 0)
                {
                    _particles.SpawnAmbientBubble();
                }
            }
            else if (MascotVisualStateInfo.IsStreaming(_state))
            {
                if ((_ambientTick % 7) == 0)
                {
                    _particles.SpawnAmbientBubble();
                }
            }
            else if ((_ambientTick % 19) == 0)
            {
                _particles.SpawnAmbientBubble();
            }
        }
    }

    internal MascotParticleSystem ParticleSystem => _particles;

    internal bool SuppressCellMicroTags
    {
        get => _suppressCellMicroTags;
        set
        {
            if (_suppressCellMicroTags != value)
            {
                _suppressCellMicroTags = value;
                _dirty = true;
            }
        }
    }

    internal float CellPixelAspect
    {
        set
        {
            _renderer.SetCellPixelAspect(value);
            _dirty = true;
        }
    }

    /// <summary>Optional theme outline RGB (0 keeps the style profile default).</summary>
    public uint OutlineRgb { get; set; }

    internal MascotRenderInput BuildRenderInput() => new()
    {
        Candidate = _candidate,
        State = _state,
        ColorMode = _renderer.ColorMode,
        Time = _simTimeMs * 0.001f,
        LookX = _lookX,
        LookY = _lookY,
        Squash = _boopPosition,
        GlassesActive = IsDealWithItActive(_renderNowMs),
        GlassesSlide = ComputeGlassesSlide(_renderNowMs),
        ActiveTools = _activeTools,
        ActiveSubagents = _activeSubagents,
        CacheHitRatio = _cacheHitRatio,
        ReducedMotion = _reducedMotion,
        IdleMicroScene = _suppressParticles ? -1 : IdleMicroScene,
        ArtStyle = _artStyle,
        CustomModel = _customModel,
        SuppressMicroTags = _suppressCellMicroTags,
        HideWater = _hideWater,
        SuppressParticles = _suppressParticles,
        OutlineRgb = OutlineRgb,
    };

    private bool RenderCurrent()
    {
        _particles.SyncMicroTags(_state, MascotMicroTags.CachePercent(_cacheHitRatio));
        bool changed = _renderer.Render(BuildRenderInput(), _particles);
        _hasFrame = true;
        _dirty = false;
        return changed;
    }

    private float ComputeGlassesSlide(long nowMs)
    {
        if (!IsDealWithItActive(nowMs))
        {
            return 0f;
        }

        if (_reducedMotion)
        {
            return 1f;
        }

        long elapsed = nowMs - _glassesStartMs;
        if (elapsed <= 0)
        {
            return 0f;
        }

        return elapsed >= GlassesSlideMs ? 1f : (float)elapsed / GlassesSlideMs;
    }
}
