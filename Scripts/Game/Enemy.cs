using System;
using Godot;
using SoundOfBullets.Core;

namespace SoundOfBullets.Game;

public enum EnemyStyle
{
    FairyBlue,
    FairyRed,
    BigFairy,
    HugeFairy,
}

/// <summary>
/// A stage enemy. Enemies reuse the very same <see cref="MoveParams"/> movement
/// model as bullets (Taisei's <c>src/enemy.c</c> does the same), so "fly in, slow
/// down, drift sideways" is a single struct.
/// </summary>
public sealed class Enemy
{
    public Cx Pos;
    public Cx PrevPos;
    public MoveParams Move;

    public double Hp = 100.0;
    public double MaxHp = 100.0;
    public double HitRadius = 28.0;

    public bool Alive = true;
    public bool IsBoss;
    public string Name = "fairy";

    /// <summary>Cannot be damaged and never counts as a target.</summary>
    public bool Invulnerable;

    /// <summary>
    /// When true the enemy never dies: reaching zero HP refills the bar and raises
    /// <see cref="OnBroken"/> (the music conductor's phases).
    /// </summary>
    public bool RefillOnBreak;

    /// <summary>Raised each time a <see cref="RefillOnBreak"/> enemy is emptied.</summary>
    public Action<Enemy>? OnBroken;

    /// <summary>Visual scale multiplier, used to pulse the conductor on the beat.</summary>
    public float Pulse = 1f;

    public EnemyStyle Style = EnemyStyle.FairyBlue;

    /// <summary>When set, the enemy is drawn with a boss character instead of a fairy.</summary>
    public BossSpriteSet? BossVisual;

    /// <summary>Seconds accumulated for the boss idle animation.</summary>
    public float VisualTime;

    /// <summary>Called every frame with the enemy's age in frames.</summary>
    public Action<Enemy, int>? Behaviour;

    public int Age;
    public int HitFlash;

    public Sprite2D? Body;
    public Sprite2D? Circle;

    /// <summary>Advances movement every tick; age, flash and behaviour once per legacy 60 Hz frame.</summary>
    public void Update(bool logicTick)
    {
        PrevPos = Pos;
        Move.Update(ref Pos);

        if (logicTick)
        {
            Age++;

            if (HitFlash > 0)
            {
                HitFlash--;
            }
        }
    }

    public void Damage(double amount)
    {
        if (!Alive || Invulnerable)
        {
            return;
        }

        Hp -= amount;
        HitFlash = 2;

        if (Hp > 0)
        {
            return;
        }

        if (RefillOnBreak)
        {
            Hp = MaxHp;
            OnBroken?.Invoke(this);
            return;
        }

        Hp = 0;
        Alive = false;
    }
}

/// <summary>
/// Loads and caches Taisei's fairy sprites. Frames come from
/// <c>atlas/special/enemy/</c>; the fairy "circle" aura is
/// <c>atlas/common/fairy_circle*.webp</c>.
/// </summary>
public static class EnemySprites
{
    private static readonly Texture2D[][] Frames = new Texture2D[4][];
    private static Texture2D? _circle;
    private static Texture2D? _circleRed;
    private static Texture2D? _circleBig;

    private static readonly string[] Names = { "fairy_blue", "fairy_red", "bigfairy", "hugefairy" };

    static EnemySprites()
    {
        for (int s = 0; s < Names.Length; s++)
        {
            Frames[s] = new Texture2D[4];
            for (int i = 0; i < 4; i++)
            {
                Frames[s][i] = GD.Load<Texture2D>($"res://Assets/Enemies/{Names[s]}_{i}.webp");
            }
        }
    }

    public static Texture2D Frame(EnemyStyle style, int index) => Frames[(int)style][index & 3];

    public static Texture2D Circle(EnemyStyle style) => style switch
    {
        EnemyStyle.FairyRed => _circleRed ??= GD.Load<Texture2D>("res://Assets/Fx/fairy_circle_red.webp"),
        EnemyStyle.HugeFairy => _circleBig ??= GD.Load<Texture2D>("res://Assets/Fx/fairy_circle_big.webp"),
        _ => _circle ??= GD.Load<Texture2D>("res://Assets/Fx/fairy_circle.webp"),
    };

    /// <summary>
    /// Taisei draws the fairy sprites at their native atlas size, which is 4x the
    /// in-game size for these frames, so the body uses a 0.5 scale here (the
    /// circle keeps Taisei's 0.8 base scale with a small breathing oscillation).
    /// </summary>
    public static float BodyScale(EnemyStyle style) => style switch
    {
        EnemyStyle.BigFairy => 0.5f,
        EnemyStyle.HugeFairy => 0.85f,
        _ => 0.55f,
    };

    public static float CircleScale(EnemyStyle style) => style switch
    {
        EnemyStyle.BigFairy => 0.62f,
        EnemyStyle.HugeFairy => 0.7f,
        _ => 0.5f,
    };

    /// <summary>Representative colour for death bursts and HUD text.</summary>
    public static Color DisplayColor(EnemyStyle style) => style switch
    {
        EnemyStyle.FairyBlue => new Color("7fc8ff"),
        EnemyStyle.FairyRed => new Color("ff8b8b"),
        EnemyStyle.BigFairy => new Color("ffd27f"),
        _ => new Color("ff9ad5"),
    };
}
