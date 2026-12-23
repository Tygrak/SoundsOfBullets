using System;
using Godot;
using SoundOfBullets.Charts;
using SoundOfBullets.Core;

namespace SoundOfBullets.Game;

public enum BulletKind
{
    Enemy,
    Player,
    Particle,
}

[Flags]
public enum BulletFlags
{
    None = 0,
    /// <summary>Don't fade in when spawned.</summary>
    NoSpawnFade = 1 << 0,
    /// <summary>Can't be grazed.</summary>
    NoGraze = 1 << 1,
    /// <summary>Can't be cleared by bombs / stage clears.</summary>
    NoClear = 1 << 2,
    /// <summary>Don't remove automatically when outside the playfield.</summary>
    NoAutoRemove = 1 << 3,
    /// <summary>Don't apply movement.</summary>
    NoMove = 1 << 4,
    /// <summary>Don't derive the sprite angle from the velocity.</summary>
    ManualAngle = 1 << 5,
    /// <summary>Survives collisions.</summary>
    Indestructible = 1 << 6,
    /// <summary>Never collides.</summary>
    NoCollision = 1 << 7,
    /// <summary>No visual effect when cleared.</summary>
    NoClearEffect = 1 << 8,
}

/// <summary>
/// A single projectile, modelled on Taisei's <c>Projectile</c> entity.
/// Fields and per-frame update order match <c>proj_update()</c> from
/// <c>src/projectile.c</c>.
///
/// Bullets are pooled and rendered through <see cref="BulletField"/>'s MultiMesh
/// batches, so a bullet holds no scene nodes of its own. Everything the hot loop
/// needs is cached at spawn time (collision radii, cull margin, render scale).
/// </summary>
public sealed class Bullet
{
    public BulletProto Proto = BulletProto.Ball;
    public BulletKind Kind = BulletKind.Enemy;
    public BulletFlags Flags = BulletFlags.None;

    public Cx Pos;
    public Cx PrevPos;
    public Cx Size = new(1, 1);
    public Cx CollisionSize = Cx.Zero;

    public MoveParams Move;
    public double Angle;
    public double AngleDelta;
    public double Scale = 1.0;
    public double Damage;
    public double Timeout;

    public Color Color = Palette.Red;

    public int BirthTime;
    public int GrazeCounter;
    public int GrazeCooldown;
    public int GrazeResetTimer;

    public bool Alive;

    /// <summary>Constant speed used by rate-limited homing (see <see cref="Patterns.Steer"/>).</summary>
    public double HomingSpeed;

    /// <summary>Target lookup for rate-limited homing (null when there is nothing to home in on).</summary>
    public Func<Cx?>? HomingTarget;

    /// <summary>Maximum turn per legacy frame for rate-limited homing.</summary>
    public double HomingTurnRate;

    /// <summary>Legacy frames the homing rule stays active.</summary>
    public int HomingFrames;

    // ---- cached per-spawn values (hot loop, keep them flat) --------------

    /// <summary>Index of the MultiMesh batch this bullet is drawn in.</summary>
    public int Batch;

    /// <summary>
    /// Persistent instance slot inside <see cref="Batch"/>. Kept for the bullet's
    /// whole lifetime so surviving bullets never swap draw order when others die.
    /// </summary>
    public int BatchSlot = -1;

    /// <summary>Current animation frame for animated prototypes (selected in the bullet shader).</summary>
    public int AnimationFrame;

    /// <summary>Half the largest sprite side, added to the viewport cull test.</summary>
    public double CullMargin;

    /// <summary>Distance beyond which no collision shape of this bullet can reach the player.</summary>
    public double CollisionReach;

    /// <summary>Sprite pixels * draw scale, before the per-bullet scale.</summary>
    public float BaseScale;

    /// <summary>True when this bullet fades in over <see cref="Constants.SpawnFadeFrames"/>.</summary>
    public bool Fading;

    /// <summary>Set once the bullet has finished fading in (avoids recomputing alpha).</summary>
    public bool FullyVisible;

    /// <summary>
    /// True when the bullet's heading can never change (constant velocity, not
    /// manually rotated). The sprite rotation is then baked at spawn, which avoids
    /// an <c>atan2</c> plus two trig calls per bullet per frame.
    /// </summary>
    public bool StaticAngle;

    /// <summary>Cached sprite rotation components for <see cref="StaticAngle"/> bullets.</summary>
    public float CosRot;
    public float SinRot;

    /// <summary>
    /// Optional per-frame behaviour, the equivalent of Taisei's <c>ProjRule</c>.
    /// Called before movement, with the projectile's age in frames.
    /// </summary>
    public Action<Bullet, int>? Rule;

    /// <summary>
    /// Optional per-physics-tick motion script callback (see <see cref="BulletMotion"/>).
    /// Called before movement with the elapsed time in seconds (1/120 at the normal tick rate).
    /// </summary>
    public Action<Bullet, double>? MotionRule;

    /// <summary>Pooled runtime state used by a controlled motion timeline (see ChartPlayer).</summary>
    public BulletMotionState? MotionState;

    public void CacheSpawnValues(BulletProto proto)
    {
        double maxSize = Math.Max(proto.Size.X, proto.Size.Y);
        CullMargin = 0.5 * maxSize;

        // 420 is Taisei's graze constant; the graze ellipse is largest on the
        // first graze (counter 0), so this is the widest this bullet can get.
        double grazeExtent = 0.5 * Math.Sqrt(420.0 * maxSize);
        double bodyExtent = 0.5 * Math.Max(proto.CollisionSize.X, proto.CollisionSize.Y);
        CollisionReach = grazeExtent + bodyExtent + 32.0;

        BaseScale = (float)(proto.PixelSize.X * proto.DrawScale);
        Fading = (Flags & BulletFlags.NoSpawnFade) == 0;
        FullyVisible = !Fading;
        StaticAngle = false;
    }

    /// <summary>
    /// Bakes the sprite rotation when the projectile's movement can never change
    /// its direction (Taisei's <c>move_linear</c>).
    /// </summary>
    public void CacheStaticAngle()
    {
        double rotation = Angle + Math.PI / 2.0;
        CosRot = (float)Math.Cos(rotation);
        SinRot = (float)Math.Sin(rotation);
        StaticAngle = true;
    }
}
