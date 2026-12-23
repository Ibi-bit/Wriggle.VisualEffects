using System.Numerics;
using Raylib_cs;

namespace Wriggle.VisualEffects;

/// <summary>Everything here is read every frame, so it can be changed while the game is running.</summary>
public sealed class FireSettings
{
    /// <summary>Particles per second from each fire.</summary>
    public float Rate = 28f;
    public float Size = 1.3f;
    /// <summary>Upward drift, in world units per second.</summary>
    public float Rise = 7f;
    public float Spread = 1f;
    public float Lifetime = 0.7f;
    public Color Hot = new(255, 225, 120, 255);
    public Color Cool = new(220, 50, 10, 255);
}

/// <summary>Particle fire. Positions and sizes are in your world units; Draw maps them to the screen.</summary>
public sealed class FireEffect
{
    private const int MaxParticles = 4000;

    private sealed class Source
    {
        public Vector2 At;
        public float Remaining, Pending;
    }

    private readonly List<Source> _sources = [];
    private readonly List<(Vector2 At, Vector2 Velocity, float Age, float Life, float Size)> _particles = [];

    public FireSettings Settings { get; } = new();

    /// <summary>Where fire is burning and how strongly (0-1, falling over its last second), e.g. for lighting.</summary>
    public IEnumerable<(Vector2 At, float Strength)> Sources => _sources.Select(s => (s.At, MathF.Min(1f, s.Remaining)));

    /// <summary>Starts a fire, or keeps one already burning at this spot going.</summary>
    public void Ignite(Vector2 at, float seconds)
    {
        foreach (var s in _sources)
            if (Vector2.DistanceSquared(s.At, at) < 1f) { s.Remaining = MathF.Max(s.Remaining, seconds); return; }
        _sources.Add(new Source { At = at, Remaining = seconds });
    }

    public void Clear()
    {
        _sources.Clear();
        _particles.Clear();
    }

    public void Update(float dt)
    {
        if (dt <= 0f) return;
        dt = MathF.Min(dt, 0.05f);
        var rng = Random.Shared;
        for (int i = _sources.Count - 1; i >= 0; i--)
        {
            var s = _sources[i];
            if ((s.Remaining -= dt) <= 0f) { _sources.RemoveAt(i); continue; }
            // Dies down over its last second.
            s.Pending += Settings.Rate * MathF.Min(1f, s.Remaining) * dt;
            for (; s.Pending >= 1f; s.Pending -= 1f)
            {
                if (_particles.Count >= MaxParticles) continue;
                var jitter = new Vector2(rng.NextSingle() - 0.5f, rng.NextSingle() - 0.5f) * 2f * Settings.Spread;
                var velocity = new Vector2((rng.NextSingle() - 0.5f) * 0.5f, -(0.5f + rng.NextSingle())) * Settings.Rise;
                _particles.Add((s.At + jitter, velocity, 0f,
                    Settings.Lifetime * (0.6f + 0.8f * rng.NextSingle()), Settings.Size * (0.6f + 0.8f * rng.NextSingle())));
            }
        }
        for (int i = _particles.Count - 1; i >= 0; i--)
        {
            var p = _particles[i];
            p.Age += dt;
            p.At += p.Velocity * dt;
            if (p.Age < p.Life) { _particles[i] = p; continue; }
            _particles[i] = _particles[^1];
            _particles.RemoveAt(_particles.Count - 1);
        }
    }

    public void Draw(Vector2 origin, float scale)
    {
        Raylib.BeginBlendMode(BlendMode.Additive);
        foreach (var p in _particles)
        {
            float k = p.Age / p.Life;
            Color c = Raylib.ColorLerp(Settings.Hot, Settings.Cool, k);
            Raylib.DrawCircleV(origin + p.At * scale, p.Size * scale * (1f - 0.7f * k), Raylib.Fade(c, 0.55f * (1f - k)));
        }
        Raylib.EndBlendMode();
    }
}
