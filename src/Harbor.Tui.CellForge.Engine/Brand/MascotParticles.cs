using System;

namespace Harbor.Tui.CellForge.Brand;

/// <summary>Particle classes drawn by the SDF renderer.</summary>
internal enum MascotParticleKind : byte
{
    Bubble = 0,
    Spark = 1,
    Sonar = 2,
    Orbiter = 3,
    MicroTagPercent = 4,
    MicroTagCheck = 5,
    MicroTagLightning = 6,
}

/// <summary>Fixed-size particle slot. Coordinates are canvas-normalized in [-1, 1].</summary>
internal struct MascotParticle
{
    public MascotParticleKind Kind;
    public float X;
    public float Y;
    public float Vx;
    public float Vy;
    public float Life;
    public float Phase;
    public float Radius;
    public float Speed;
    public byte TagValue;
    public bool Alive;
}

/// <summary>
/// Deterministic fixed-capacity ring buffer for bubbles, sparks, sonar pulses
/// and subagent orbiters. Every operation is allocation-free.
/// </summary>
internal sealed class MascotParticleSystem
{
    public const int Capacity = 12;
    public const int MaxOrbiters = 6;

    private readonly MascotParticle[] _particles = new MascotParticle[Capacity];
    private int _next;
    private uint _rng = 0x9E37_79B9u;
    private int _desiredOrbiters;
    private byte _tagState = 0xFF;
    private byte _tagValue;

    /// <summary>Alive particle count.</summary>
    public int Count
    {
        get
        {
            int count = 0;
            for (int i = 0; i < Capacity; i++)
            {
                if (_particles[i].Alive)
                {
                    count++;
                }
            }

            return count;
        }
    }

    /// <summary>Alive orbiter count.</summary>
    public int OrbiterCount
    {
        get
        {
            int count = 0;
            for (int i = 0; i < Capacity; i++)
            {
                if (_particles[i].Alive && _particles[i].Kind == MascotParticleKind.Orbiter)
                {
                    count++;
                }
            }

            return count;
        }
    }

    /// <summary>Direct slot view for the renderer.</summary>
    public ReadOnlySpan<MascotParticle> Particles => _particles;

    /// <summary>
    /// Keeps at most one micro-tag slot in sync with the current state
    /// (92% on CacheJackpot, checkmark on Success, lightning on ToolBash).
    /// Steady-state calls allocate nothing and leave unrelated particles alone.
    /// </summary>
    public void SyncMicroTags(MascotVisualState state, byte value)
    {
        byte stateKey = (byte)state;
        if (_tagState == stateKey && _tagValue == value)
        {
            return;
        }

        _tagState = stateKey;
        _tagValue = value;
        for (int i = 0; i < Capacity; i++)
        {
            if ((byte)_particles[i].Kind >= (byte)MascotParticleKind.MicroTagPercent)
            {
                _particles[i] = default;
            }
        }

        MascotParticleKind kind = state switch
        {
            MascotVisualState.CacheJackpot => MascotParticleKind.MicroTagPercent,
            MascotVisualState.Success => MascotParticleKind.MicroTagCheck,
            MascotVisualState.ToolBash => MascotParticleKind.MicroTagLightning,
            _ => MascotParticleKind.Bubble,
        };
        if ((byte)kind < (byte)MascotParticleKind.MicroTagPercent)
        {
            return;
        }

        ref MascotParticle particle = ref Acquire();
        particle = default;
        particle.Kind = kind;
        particle.X = 0.42f;
        particle.Y = 0.30f;
        particle.TagValue = value;
        particle.Radius = 1f;
        particle.Alive = true;
    }

    /// <summary>Sets the requested orbiter count, clamped to <see cref="MaxOrbiters" />.</summary>
    public void SetActiveSubagents(int count)
    {
        int desired = Math.Clamp(count, 0, MaxOrbiters);
        _desiredOrbiters = desired;
        SyncOrbiters();
    }

    /// <summary>Deactivates every slot and drops the orbiter request.</summary>
    public void Clear()
    {
        Array.Clear(_particles, 0, Capacity);
        _next = 0;
        _desiredOrbiters = 0;
        _tagState = 0xFF;
    }

    /// <summary>Adds a single rising bubble.</summary>
    public void SpawnBubble(float x, float y, float riseSpeed, float life)
    {
        ref MascotParticle particle = ref Acquire();
        particle = default;
        particle.Kind = MascotParticleKind.Bubble;
        particle.X = x;
        particle.Y = y;
        particle.Vy = riseSpeed;
        particle.Life = life;
        particle.Speed = 3.0f + (NextUnit() * 2.0f);
        particle.Phase = NextUnit() * 6.2831853f;
        particle.Radius = 1.0f;
        particle.Alive = true;
    }

    /// <summary>Adds an ambient bubble at the waterline.</summary>
    public void SpawnAmbientBubble()
    {
        float x = ((NextUnit() * 2f) - 1f) * 0.55f;
        float speed = 0.24f + (NextUnit() * 0.18f);
        SpawnBubble(x, -0.46f, speed, 2.4f + (NextUnit() * 1.2f));
    }

    /// <summary>Adds a spark with an explicit velocity.</summary>
    public void SpawnSpark(float x, float y, float vx, float vy, float life)
    {
        ref MascotParticle particle = ref Acquire();
        particle = default;
        particle.Kind = MascotParticleKind.Spark;
        particle.X = x;
        particle.Y = y;
        particle.Vx = vx;
        particle.Vy = vy;
        particle.Life = life;
        particle.Alive = true;
    }

    /// <summary>Adds a sonar ring pulse at the mascot center.</summary>
    public void SpawnSonarPulse()
    {
        ref MascotParticle particle = ref Acquire();
        particle = default;
        particle.Kind = MascotParticleKind.Sonar;
        particle.X = 0f;
        particle.Y = 0.02f;
        particle.Radius = 0.02f;
        particle.Speed = 0.85f;
        particle.Life = 1.25f;
        particle.Alive = true;
    }

    /// <summary>Boop burst: three bubbles and four sparks around the center.</summary>
    public void BoopBurst()
    {
        for (int i = 0; i < 3; i++)
        {
            float offset = ((i - 1) * 0.16f) + ((NextUnit() - 0.5f) * 0.08f);
            SpawnBubble(offset, -0.10f + ((NextUnit() - 0.5f) * 0.12f), 0.35f + (NextUnit() * 0.25f), 1.5f + (NextUnit() * 0.6f));
        }

        for (int i = 0; i < 4; i++)
        {
            float angle = (i * 1.5707964f) + (NextUnit() * 0.7f);
            float speed = 0.42f + (NextUnit() * 0.28f);
            SpawnSpark(
                MathF.Cos(angle) * 0.12f,
                0.05f + (MathF.Sin(angle) * 0.12f),
                MathF.Cos(angle) * speed,
                MathF.Sin(angle) * speed,
                0.55f + (NextUnit() * 0.35f));
        }
    }

    /// <summary>Advances every particle by <paramref name="dt" /> seconds.</summary>
    public void Update(float dt)
    {
        for (int i = 0; i < Capacity; i++)
        {
            ref MascotParticle particle = ref _particles[i];
            if (!particle.Alive)
            {
                continue;
            }

            switch (particle.Kind)
            {
                case MascotParticleKind.Bubble:
                    particle.Phase += particle.Speed * dt;
                    particle.X += (particle.Vx + (MathF.Sin(particle.Phase) * 0.045f)) * dt;
                    particle.Y += particle.Vy * dt;
                    particle.Life -= dt;
                    if (particle.Life <= 0f || particle.Y > 1.15f)
                    {
                        particle.Alive = false;
                    }

                    break;
                case MascotParticleKind.Spark:
                    particle.Vy -= 0.85f * dt;
                    particle.X += particle.Vx * dt;
                    particle.Y += particle.Vy * dt;
                    particle.Life -= dt;
                    if (particle.Life <= 0f)
                    {
                        particle.Alive = false;
                    }

                    break;
                case MascotParticleKind.Sonar:
                    particle.Radius += particle.Speed * dt;
                    particle.Life -= dt;
                    if (particle.Life <= 0f)
                    {
                        particle.Alive = false;
                    }

                    break;
                case MascotParticleKind.MicroTagPercent:
                case MascotParticleKind.MicroTagCheck:
                case MascotParticleKind.MicroTagLightning:
                    break;
                default:
                    particle.Phase += particle.Speed * dt;
                    particle.X = MathF.Cos(particle.Phase) * particle.Radius;
                    particle.Y = (MathF.Sin(particle.Phase) * particle.Radius * 0.48f) + 0.04f;
                    break;
            }
        }

        if (_desiredOrbiters > 0)
        {
            SyncOrbiters();
        }
    }

    private void SyncOrbiters()
    {
        int aliveOrbiters = 0;
        int lastOrbiter = -1;
        for (int i = 0; i < Capacity; i++)
        {
            if (_particles[i].Alive && _particles[i].Kind == MascotParticleKind.Orbiter)
            {
                aliveOrbiters++;
                lastOrbiter = i;
            }
        }

        int desired = _desiredOrbiters;
        while (aliveOrbiters > desired && lastOrbiter >= 0)
        {
            _particles[lastOrbiter] = default;
            aliveOrbiters--;
            lastOrbiter = -1;
            for (int i = Capacity - 1; i >= 0; i--)
            {
                if (_particles[i].Alive && _particles[i].Kind == MascotParticleKind.Orbiter)
                {
                    lastOrbiter = i;
                    break;
                }
            }
        }

        while (aliveOrbiters < desired)
        {
            ref MascotParticle particle = ref Acquire();
            particle = default;
            particle.Kind = MascotParticleKind.Orbiter;
            particle.Phase = (aliveOrbiters * 1.5707964f) + 0.4f;
            particle.Radius = 0.62f + ((aliveOrbiters % 2) * 0.12f);
            particle.Speed = 0.85f + (aliveOrbiters * 0.13f);
            particle.X = MathF.Cos(particle.Phase) * particle.Radius;
            particle.Y = (MathF.Sin(particle.Phase) * particle.Radius * 0.48f) + 0.04f;
            particle.Alive = true;
            aliveOrbiters++;
        }
    }

    private ref MascotParticle Acquire()
    {
        for (int i = 0; i < Capacity; i++)
        {
            int index = (_next + i) % Capacity;
            if (!_particles[index].Alive)
            {
                _next = (index + 1) % Capacity;
                return ref _particles[index];
            }
        }

        for (int i = 0; i < Capacity; i++)
        {
            int index = (_next + i) % Capacity;
            if (_particles[index].Kind != MascotParticleKind.Orbiter)
            {
                _next = (index + 1) % Capacity;
                return ref _particles[index];
            }
        }

        int fallback = _next;
        _next = (_next + 1) % Capacity;
        return ref _particles[fallback];
    }

    private float NextUnit()
    {
        uint x = _rng;
        x ^= x << 13;
        x ^= x >> 17;
        x ^= x << 5;
        _rng = x;
        return (x & 0x00FF_FFFFu) / 16_777_216f;
    }
}
