using System;
using Godot;
using SoundOfBullets.Audio;
using SoundOfBullets.Core;
using SoundOfBullets.Game;

namespace SoundOfBullets.UI;

/// <summary>
/// Screen-space HUD: score / damage / hits / graze / lives on the right panel, a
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
    private Label _hitsValue = null!;
    private Label _grazeValue = null!;
    private Label _livesValue = null!;
    private Label _bombsValue = null!;
    private Label _bossCaption = null!;
    private Label _bossName = null!;
    private Label _banner = null!;
    private Label _state = null!;
    private Label _songName = null!;
    private Label _songInfo = null!;
    private Label _songStatus = null!;
    private Label _chartLine = null!;

    private ColorRect _bossBarBack = null!;
    private ColorRect _bossBarFill = null!;
    private ColorRect _songBarBack = null!;
    private ColorRect _songBarFill = null!;

    private Control _restartHold = null!;
    private ColorRect _restartHoldFill = null!;
    private Label _restartHoldLabel = null!;

    /// <summary>Width of the hold-to-restart bar, in pixels (matches the scene).</summary>
    private const float RestartBarWidth = 220f;

    private float _bannerAge = 999f;

    public override void _Ready()
    {
        _scoreValue = GetNode<Label>("ScoreValue");
        _damageValue = GetNode<Label>("DamageValue");
        _hitsValue = GetNode<Label>("HitsValue");
        _grazeValue = GetNode<Label>("GrazeValue");
        _livesValue = GetNode<Label>("LivesValue");
        _bombsValue = GetNode<Label>("BombsValue");
        _bossCaption = GetNode<Label>("BossCaption");
        _bossName = GetNode<Label>("BossName");
        _banner = GetNode<Label>("Banner");
        _state = GetNode<Label>("State");
        _songName = GetNode<Label>("SongName");
        _songInfo = GetNode<Label>("SongInfo");
        _songStatus = GetNode<Label>("SongStatus");
        _chartLine = GetNode<Label>("ChartLine");

        _bossBarBack = GetNode<ColorRect>("BossBarBack");
        _bossBarFill = GetNode<ColorRect>("BossBarFill");
        _songBarBack = GetNode<ColorRect>("SongBarBack");
        _songBarFill = GetNode<ColorRect>("SongBarFill");

        _restartHold = GetNode<Control>("RestartHold");
        _restartHoldFill = GetNode<ColorRect>("RestartHold/RestartHoldFill");
        _restartHoldLabel = GetNode<Label>("RestartHold/RestartHoldLabel");

        _bossBarBack.Visible = false;
        _bossBarFill.Visible = false;
        _songBarBack.Visible = false;
        _songBarFill.Visible = false;
        _banner.Visible = false;
        _restartHold.Visible = false;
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

        _scoreValue.Text = game.Score.ToString("N0", n);
        _damageValue.Text = "DMG   " + game.DamagePoints.ToString("N0", n);
        _hitsValue.Text = game.HitsTaken == 0
            ? "HITS  0"
            : "HITS  " + game.HitsTaken.ToString(n) + "  -" + game.HitPenaltyTotal.ToString("N0", n);
        _hitsValue.AddThemeColorOverride("font_color",
            game.HitsTaken == 0 ? new Color(0.7f, 0.8f, 0.9f) : new Color(1f, 0.45f, 0.5f));
        _grazeValue.Text = "GRAZE " + game.GrazeCount.ToString(n) + "  +" + game.GrazeScore.ToString("N0", n);

        _livesValue.Text = game.Player.Lives.ToString(n);
        _bombsValue.Text = game.Player.Bombs.ToString(n);

        if (game.IsDeathScreenOpen)
        {
            _state.Text = "DOWN\nR restart  ENTER continue";
        }
        else if (game.Player.GameOver)
        {
            _state.Text = "GAME OVER\nhold R";
        }
        else if (game.IsPaused)
        {
            _state.Text = "PAUSED";
        }
        else
        {
            _state.Text = string.Empty;
        }

        Enemy? boss = game.Enemies.Boss;
        bool musicMode = game.Music != null && game.Music.IsDriving;

        if (musicMode)
        {
            _bossCaption.Text = "NOW PLAYING";
            _bossName.Text = game.Music!.SongName;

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
            _bossCaption.Text = "BOSS";
            _bossName.Text = game.BossName;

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
            _bossName.Text = string.Empty;
            _songBarBack.Visible = false;
            _songBarFill.Visible = false;
        }

        SyncMusicPanel(game);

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

    /// <summary>Song name, BPM/key and the load/analysis status.</summary>
    private void SyncMusicPanel(GameRoot game)
    {
        if (game.Music == null)
        {
            _songName.Text = string.Empty;
            _songInfo.Text = string.Empty;
            _songStatus.Text = string.Empty;
            _chartLine.Text = string.Empty;
            return;
        }

        _songName.Text = game.Music.State == MusicState.Unavailable
            ? "(classic stage)"
            : game.Music.SongName;

        int lyricLines = game.Music.Lyrics?.Count ?? 0;

        _chartLine.Text = game.Music.HasChart
            ? $"chart {game.Music.Chart!.Notes.Count} notes" +
              $"{(lyricLines > 0 ? $"  {lyricLines} lyric lines" : string.Empty)}  -  Esc > Edit chart"
            : string.Empty;

        SongAnalysis? analysis = game.Music.Analysis;

        if (analysis != null && game.Music.State == MusicState.Playing)
        {
            if (analysis.Genre == "chart")
            {
                // A saved chart is playing: the tempo comes from the file, but there is
                // no drum analysis behind it.
                _songInfo.Text = $"{analysis.Bpm:0.0} BPM";
                _songStatus.Text = $"{game.Music.SongIndex + 1}/{game.Music.Songs.Count}";
            }
            else
            {
                _songInfo.Text = $"{analysis.Bpm:0.0} BPM  {analysis.KeyName}";
                _songStatus.Text = $"kick {analysis.KickCount}  snare {analysis.SnareCount}  hat {analysis.HatCount}  " +
                                   $"{game.Music.SongIndex + 1}/{game.Music.Songs.Count}";
            }
        }
        else
        {
            _songInfo.Text = string.Empty;
            _songStatus.Text = game.Music.StatusLine;
        }
    }
}
