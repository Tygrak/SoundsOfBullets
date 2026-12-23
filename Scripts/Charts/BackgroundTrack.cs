using System;
using Godot;

namespace SoundOfBullets.Charts;

/// <summary>
/// One chart background/particle cue. <c>background</c> cues change the backdrop
/// colour and particle visibility; <c>particles</c> cues separately change the
/// particle style, count, scale and speed. All changes can fade over
/// <see cref="Fade"/> seconds, and fields left unspecified keep their previous value.
/// </summary>
public sealed class BackgroundCue
{
    /// <summary>True for a <c>particles ...</c> line, false for <c>background ...</c>.</summary>
    public bool IsParticles;

    public float Time;
    public bool HasColor;
    public Color Color = new(0f, 0f, 0f, 1f);
    public bool HasParticleColor;
    public Color ParticleColor = new(0.9f, 0.95f, 1f, 1f);
    public bool? Particles;
    public string Style = string.Empty;
    public int? Count;
    public float? Speed;
    public float? Scale;
    public float Fade = BackgroundTrack.DefaultFade;

    public BackgroundCue Clone() => (BackgroundCue)MemberwiseClone();
}

/// <summary>The fully resolved background state at one instant.</summary>
public struct BackgroundLook
{
    public const int DefaultParticleCount = 130;

    public Color Color;
    public Color ParticleColor;
    /// <summary>Particle opacity 0..1; fades when particles are toggled.</summary>
    public float Particles;
    public bool Snow;
    public float Speed;
    public float Scale;
    public float Count;

    public static BackgroundLook Default(Color color, bool particles, Color particleColor) => new()
    {
        Color = new Color(color.R, color.G, color.B, 1f),
        ParticleColor = new Color(particleColor.R, particleColor.G, particleColor.B, 1f),
        Particles = particles ? 1f : 0f,
        Snow = false,
        Speed = 1f,
        Scale = 1f,
        Count = DefaultParticleCount,
    };

    public static BackgroundLook Lerp(BackgroundLook a, BackgroundLook b, float t)
    {
        return new BackgroundLook
        {
            Color = a.Color.Lerp(b.Color, t),
            ParticleColor = a.ParticleColor.Lerp(b.ParticleColor, t),
            Particles = Mathf.Lerp(a.Particles, b.Particles, t),
            Snow = t >= 0.5f ? b.Snow : a.Snow,
            Speed = Mathf.Lerp(a.Speed, b.Speed, t),
            Scale = Mathf.Lerp(a.Scale, b.Scale, t),
            Count = Mathf.Lerp(a.Count, b.Count, t),
        };
    }
}

/// <summary>
/// Evaluates a chart's background and particle cues for any clock position. Pure
/// and stateless, so playing, pausing, scrubbing and editor preview all agree.
/// </summary>
public static class BackgroundTrack
{
    public const float DefaultFade = 1.5f;

    public static BackgroundLook Evaluate(Chart? chart, float time, Color baseColor, bool baseParticles,
        Color baseParticleColor)
    {
        BackgroundLook current = BackgroundLook.Default(baseColor, baseParticles, baseParticleColor);

        if (chart == null || chart.BackgroundCues.Count == 0)
        {
            return current;
        }

        var cues = chart.BackgroundCues;

        for (int i = 0; i < cues.Count; i++)
        {
            BackgroundCue cue = cues[i];

            if (cue.Time > time + 0.0001f)
            {
                break;
            }

            BackgroundLook target = current;

            if (cue.HasColor)
            {
                target.Color = new Color(cue.Color.R, cue.Color.G, cue.Color.B, 1f);
            }

            if (cue.HasParticleColor)
            {
                target.ParticleColor = new Color(cue.ParticleColor.R, cue.ParticleColor.G,
                    cue.ParticleColor.B, 1f);
            }

            if (cue.Particles.HasValue)
            {
                target.Particles = cue.Particles.Value ? 1f : 0f;
            }

            if (cue.Style.Length > 0)
            {
                target.Snow = cue.Style.Equals("snow", StringComparison.OrdinalIgnoreCase);
            }

            if (cue.Speed.HasValue)
            {
                target.Speed = cue.Speed.Value;
            }

            if (cue.Scale.HasValue)
            {
                target.Scale = cue.Scale.Value;
            }

            if (cue.Count.HasValue)
            {
                target.Count = cue.Count.Value;
            }

            float fade = cue.Fade;

            if (fade > 0f && time < cue.Time + fade)
            {
                float p = Mathf.Clamp((time - cue.Time) / fade, 0f, 1f);
                p = p * p * (3f - 2f * p);
                current = BackgroundLook.Lerp(current, target, p);
            }
            else
            {
                current = target;
            }
        }

        // The options toggle is a master switch: turning falling particles off
        // hides them everywhere, even on charts whose cues set particles=on.
        if (!baseParticles)
        {
            current.Particles = 0f;
        }

        return current;
    }
}
