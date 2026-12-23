using System;
using Godot;
using SoundOfBullets.Core;
using SoundOfBullets.Game;

namespace SoundOfBullets.UI;

/// <summary>
/// Screen-space HUD: score / damage / graze / lives on the right panel, a
/// boss gauge (and song position in music mode) across the top of the playfield,
/// and transient banners.
///
/// The layout lives in <c>Scenes/Main.tscn</c> under the <c>Hud</c> node; this
/// script only writes into it.
/// </summary>
public partial class Hud : CanvasLayer
{
    private Label _scoreValue = null!;
    private Label _damageValue = null!;
    private Label _grazeValue = null!;
    private Label _livesValue = null!;
    private Label _bombsValue = null!;
    private Label _bossCaption = null!;
    private Label _bossName = null!;
    private Label _banner = null!;
    private Label _state = null!;

    private ColorRect _bossBarBack = null!;
    private ColorRect _bossBarFill = null!;
    private ColorRect _songBarBack = null!;
    private ColorRect _songBarFill = null!;

    private Control _restartHold = null!;
    private ColorRect _restartHoldFill = null!;
    private Label _restartHoldLabel = null!;
    private BossPositionBlob _bossBlob = null!;

    /// <summary>Width of the hold-to-restart bar, in pixels (matches the scene).</summary>
    private const float RestartBarWidth = 220f;

    private float _bannerAge = 999f;

    // Cached text sources so the HUD does not allocate strings every physics tick.
    private int _hudTick;
    private int _shownScore = int.MinValue;
    private int _shownDamage = int.MinValue;
    private int _shownGrazeCount = int.MinValue;
    private int _shownGrazeScore = int.MinValue;
    private int _shownLives = int.MinValue;
    private int _shownBombs = int.MinValue;
    private int _shownHudState = int.MinValue;
    private string _shownBossCaption = "\u0000";
    private string _shownBossName = "\u0000";

    public override void _Ready()
    {
        _scoreValue = GetNode<Label>("ScoreValue");
        _damageValue = GetNode<Label>("DamageValue");
        _grazeValue = GetNode<Label>("GrazeValue");
        _livesValue = GetNode<Label>("LivesValue");
        _bombsValue = GetNode<Label>("BombsValue");
        _bossCaption = GetNode<Label>("BossCaption");
        _bossName = GetNode<Label>("BossName");
        _banner = GetNode<Label>("Banner");
        _state = GetNode<Label>("State");

        _bossBarBack = GetNode<ColorRect>("BossBarBack");
        _bossBarFill = GetNode<ColorRect>("BossBarFill");
        _songBarBack = GetNode<ColorRect>("SongBarBack");
        _songBarFill = GetNode<ColorRect>("SongBarFill");

        _restartHold = GetNode<Control>("RestartHold");
        _restartHoldFill = GetNode<ColorRect>("RestartHold/RestartHoldFill");
        _restartHoldLabel = GetNode<Label>("RestartHold/RestartHoldLabel");
        _bossBlob = GetNode<BossPositionBlob>("BossBlob");

        _bossBarBack.Visible = false;
        _bossBarFill.Visible = false;
        _songBarBack.Visible = false;
        _songBarFill.Visible = false;
        _banner.Visible = false;
        _restartHold.Visible = false;
        _bossBlob.Visible = false;
    }

    /// <summary>
    /// Progress of the hold-to-restart gesture, 0 for "not holding". Draws a small
    /// bar under the playfield with the label, so the hold is clearly a hold and a
    /// tap visibly does nothing.
    /// </summary>
    public void SetRestartHold(float progress)
    {
        bool show = progress > 0.001f;
        _restartHold.Visible = show;

        if (!show)
        {
            _restartHoldFill.Size = new Vector2(0f, 8f);
            return;
        }

        float p = Mathf.Clamp(progress, 0f, 1f);
        _restartHoldFill.Size = new Vector2(RestartBarWidth * p, 8f);

        // Brighten as the gesture completes; the bar is the actual feedback.
        _restartHoldLabel.AddThemeColorOverride("font_color",
            p > 0.75f ? new Color(1f, 0.95f, 0.8f) : new Color(1f, 0.82f, 0.5f));
        _restartHoldFill.Color = new Color(1f, 0.55f + 0.3f * p, 0.25f, 0.95f);
    }

    public void ShowBanner(string text, Color color)
    {
        _banner.Text = text;
        _bannerAge = 0f;
        _banner.Visible = true;
        _banner.AddThemeColorOverride("font_color", color);
        _banner.Modulate = Colors.White;
    }

    public void HideBanner()
    {
        _bannerAge = 999f;
        _banner.Visible = false;
    }

    public void Sync(GameRoot game, double delta)
    {
        // Invariant formatting so the readout does not change with the OS locale.
        var n = System.Globalization.CultureInfo.InvariantCulture;

        // Score/damage/graze change every time a shot connects; refresh their text
        // at 10 Hz instead of allocating strings or reflowing labels every tick.
        _hudTick++;
        bool refreshStats = _hudTick % 12 == 0;

        int score = game.Score;

        if (refreshStats && score != _shownScore)
        {
            _shownScore = score;
            _scoreValue.Text = score.ToString("N0", n);
        }

        int damage = game.DamagePoints;

        if (refreshStats && damage != _shownDamage)
        {
            _shownDamage = damage;
            _damageValue.Text = "DMG   " + damage.ToString("N0", n);
        }

        if (refreshStats && (game.GrazeCount != _shownGrazeCount || game.GrazeScore != _shownGrazeScore))
        {
            _shownGrazeCount = game.GrazeCount;
            _shownGrazeScore = game.GrazeScore;
            _grazeValue.Text = "GRAZE " + _shownGrazeCount.ToString(n) + "  +" + _shownGrazeScore.ToString("N0", n);
        }

        if (game.Player.Lives != _shownLives)
        {
            _shownLives = game.Player.Lives;
            _livesValue.Text = _shownLives.ToString(n);
        }

        if (game.Player.Bombs != _shownBombs)
        {
            _shownBombs = game.Player.Bombs;
            _bombsValue.Text = _shownBombs.ToString(n);
        }

        int hudState = game.IsDeathScreenOpen ? 0 : game.Player.GameOver ? 1 : game.IsPaused ? 2 : 3;

        if (hudState != _shownHudState)
        {
            _shownHudState = hudState;
            _state.Text = hudState switch
            {
                0 => string.Empty,
                1 => "GAME OVER\nhold R",
                2 => "PAUSED",
                _ => string.Empty,
            };
        }

        Enemy? boss = game.Enemies.Boss;
        bool musicMode = game.Music != null && game.Music.IsDriving;

        if (musicMode)
        {
            SetLabelText(_bossCaption, ref _shownBossCaption, "NOW PLAYING");
            SetLabelText(_bossName, ref _shownBossName, game.Music!.SongName);

            // Boss gauge = conductor health (it can be shot), thin bar = song position.
            if (boss != null)
            {
                _bossBarBack.Visible = true;
                _bossBarFill.Visible = true;

                float hp = (float)(boss.Hp / Math.Max(1.0, boss.MaxHp));
                _bossBarFill.Size = new Vector2(480f * Mathf.Clamp(hp, 0f, 1f), 5);
                _bossBarFill.Color = new Color(1f, 0.35f, 0.45f, 0.95f);
            }
            else
            {
                _bossBarBack.Visible = false;
                _bossBarFill.Visible = false;
            }

            _songBarBack.Visible = true;
            _songBarFill.Visible = true;
            _songBarFill.Size = new Vector2(480f * Mathf.Clamp(game.Music.SongProgress, 0f, 1f), 2);
        }
        else if (boss != null)
        {
            _bossBarBack.Visible = true;
            _bossBarFill.Visible = true;
            SetLabelText(_bossCaption, ref _shownBossCaption, "BOSS");
            SetLabelText(_bossName, ref _shownBossName, game.BossName);

            float ratio = (float)(boss.Hp / boss.MaxHp);
            _bossBarFill.Size = new Vector2(480f * Mathf.Clamp(ratio, 0f, 1f), 5);
            _bossBarFill.Color = new Color(1f, 0.3f, 0.4f, 0.95f);
            _songBarBack.Visible = false;
            _songBarFill.Visible = false;
        }
        else
        {
            _bossBarBack.Visible = false;
            _bossBarFill.Visible = false;
            SetLabelText(_bossName, ref _shownBossName, string.Empty);
            _songBarBack.Visible = false;
            _songBarFill.Visible = false;
        }

        bool showBossBlob = GameSettings.BossPositionBlob && boss != null;
        _bossBlob.Visible = showBossBlob;

        if (showBossBlob)
        {
            _bossBlob.SetBossX((float)boss!.Pos.X);
        }

        // Banner fade.
        if (_bannerAge < 120f)
        {
            _bannerAge += (float)delta * 60f;

            float t = _bannerAge / 120f;
            float alpha = t < 0.15f ? t / 0.15f : 1f - Mathf.Max(0f, (t - 0.55f) / 0.45f);

            _banner.Modulate = new Color(1f, 1f, 1f, Mathf.Clamp(alpha, 0f, 1f));
            _banner.Visible = alpha > 0.01f;
        }
    }

    /// <summary>Writes a label only when its cached text actually changed.</summary>
    private static void SetLabelText(Label label, ref string cache, string text)
    {
        if (!string.Equals(cache, text, StringComparison.Ordinal))
        {
            cache = text;
            label.Text = text;
        }
    }

}
