using System;
using Godot;
using SoundOfBullets.Audio;
using SoundOfBullets.Charts;
using SoundOfBullets.Core;

namespace SoundOfBullets.Menu;

/// <summary>
/// Results screen shown when a track finishes: a clean card with the score,
/// score breakdown, run stats and replay/next/menu buttons. All layout lives in
/// <c>Scenes/Result.tscn</c>; this script fills in the values and wires the buttons.
/// </summary>
public partial class ResultScreen : Control
{
    private static readonly Color Positive = new(0.47f, 0.93f, 0.86f, 1f);
    private static readonly Color Gold = new(1f, 0.82f, 0.45f, 1f);
    private static readonly Color Coral = new(1f, 0.45f, 0.52f, 1f);
    private static readonly Color Muted = new(0.52f, 0.6f, 0.74f, 1f);
    private static readonly Color Accent = new(0.37f, 0.94f, 0.85f, 1f);

    private Label _song = null!;
    private Label _score = null!;
    private Label _perfection = null!;
    private Label _badgeText = null!;
    private Label _damageValue = null!;
    private Label _grazeValue = null!;
    private Label _bonusValue = null!;
    private Label _hitValue = null!;
    private Label _continueValue = null!;
    private Label _perfectionValue = null!;
    private Label _totalValue = null!;
    private Label _statHits = null!;
    private Label _statDps = null!;
    private Label _statBombs = null!;
    private Label _statGraze = null!;
    private Label _hint = null!;
    private Button _replay = null!;
    private Button _next = null!;
    private Button _menuButton = null!;

    private SongLibrary? _library;
    private int _frames;

    public override void _Ready()
    {
        _song = GetNode<Label>("Card/Song");
        _score = GetNode<Label>("Card/ScoreValue");
        _perfection = GetNode<Label>("Card/PerfectionLabel");
        _badgeText = GetNode<Label>("Card/Badge/BadgeText");
        _damageValue = GetNode<Label>("Card/DamageValue");
        _grazeValue = GetNode<Label>("Card/GrazeValue");
        _bonusValue = GetNode<Label>("Card/BonusValue");
        _hitValue = GetNode<Label>("Card/HitValue");
        _continueValue = GetNode<Label>("Card/ContinueValue");
        _perfectionValue = GetNode<Label>("Card/PerfectionValue");
        _totalValue = GetNode<Label>("Card/TotalValue");
        _statHits = GetNode<Label>("Card/TileHits/Value");
        _statDps = GetNode<Label>("Card/TileDps/Value");
        _statBombs = GetNode<Label>("Card/TileBombs/Value");
        _statGraze = GetNode<Label>("Card/TileGraze/Value");
        _hint = GetNode<Label>("Card/Hint");
        _replay = GetNode<Button>("Card/Buttons/Replay");
        _next = GetNode<Button>("Card/Buttons/Next");
        _menuButton = GetNode<Button>("Card/Buttons/Menu");

        RunResult? result = Session.LastResult;

        _replay.Pressed += OnReplay;
        _next.Pressed += OnNext;
        _menuButton.Pressed += OnMenu;

        if (result == null)
        {
            _song.Text = "no run to show";
            _score.Text = "0";
            _badgeText.Text = "NO RUN";
            _perfection.Text = string.Empty;
            _damageValue.Text = "+0";
            _grazeValue.Text = "+0";
            _bonusValue.Text = "+0";
            _hitValue.Text = "0";
            _continueValue.Text = "0";
            _perfectionValue.Text = "0";
            _totalValue.Text = "0";
            _statHits.Text = "0";
            _statDps.Text = "0";
            _statBombs.Text = "0";
            _statGraze.Text = "0";
            _next.Disabled = true;
            _replay.GrabFocus();
            return;
        }

        var n = System.Globalization.CultureInfo.InvariantCulture;

        _song.Text = result.Song;
        _score.Text = result.Score.ToString("N0", n);

        _damageValue.Text = "+" + result.DamagePoints.ToString("N0", n);
        _grazeValue.Text = "+" + result.Graze.ToString("N0", n);
        _bonusValue.Text = "+" + result.Bonus.ToString("N0", n);
        _damageValue.AddThemeColorOverride("font_color", Positive);
        _grazeValue.AddThemeColorOverride("font_color", Positive);
        _bonusValue.AddThemeColorOverride("font_color", Positive);

        if (result.HitPenalty > 0)
        {
            _hitValue.Text = "-" + result.HitPenalty.ToString("N0", n);
            _hitValue.AddThemeColorOverride("font_color", Coral);
        }
        else
        {
            _hitValue.Text = "0";
            _hitValue.AddThemeColorOverride("font_color", Muted);
        }

        if (result.ContinuePenalty > 0)
        {
            _continueValue.Text = "-" + result.ContinuePenalty.ToString("N0", n);
            _continueValue.AddThemeColorOverride("font_color", Coral);
        }
        else
        {
            _continueValue.Text = "0";
            _continueValue.AddThemeColorOverride("font_color", Muted);
        }

        if (result.PerfectionBonus > 0)
        {
            _perfectionValue.Text = "+" + result.PerfectionBonus.ToString("N0", n);
            _perfectionValue.AddThemeColorOverride("font_color", Gold);
            _perfection.Text = "PERFECT BONUS EARNED";
            _badgeText.Text = "PERFECT RUN";
            _badgeText.AddThemeColorOverride("font_color", Gold);
        }
        else
        {
            _perfectionValue.Text = "0";
            _perfectionValue.AddThemeColorOverride("font_color", Muted);
            _perfection.Text = string.Empty;
            _badgeText.Text = result.Continues > 0 ? "CONTINUED" : "RUN COMPLETE";
            _badgeText.AddThemeColorOverride("font_color", result.Continues > 0 ? Gold : Accent);
        }

        _totalValue.Text = result.Score.ToString("N0", n);

        _statHits.Text = result.Hits.ToString("N0", n);
        _statDps.Text = result.DamagePerSecond.ToString("N0", n);
        _statBombs.Text = result.BombsUsed.ToString(n);
        _statGraze.Text = result.GrazeCount.ToString("N0", n);

        if (result.IsValidation)
        {
            _badgeText.Text = "VALIDATION";
            _badgeText.AddThemeColorOverride("font_color", Accent);
            string candidate = $"AUTHOR SCORE {result.AuthorScoreCandidate.ToString("N0", n)}";

            if (result.AuthorScore > 0)
            {
                _perfection.Text = $"{candidate}  -  PREVIOUS {result.AuthorScore.ToString("N0", n)}";
            }
            else
            {
                _perfection.Text = candidate + "  (hits removed)";
            }

            _perfection.AddThemeColorOverride("font_color", Gold);
            _replay.Text = "Accept score";
            _next.Text = "Back to editor";
            _next.Disabled = false;
            _hint.Text = "ENTER  accept author score     ESC  back to editor";
        }
        else if (result.IsAutoplay)
        {
            _library = new SongLibrary();
            _next.Disabled = _library.Count < 2;
            _hint.Text = "ENTER  select     ESC  menu";
            _badgeText.Text = "AUTOPLAY";
            _badgeText.AddThemeColorOverride("font_color", Accent);
            _perfection.Text = "SCORE NOT SAVED";
            _perfection.AddThemeColorOverride("font_color", Muted);
        }
        else
        {
            _library = new SongLibrary();
            _next.Disabled = _library.Count < 2;
            _hint.Text = "ENTER  select     ESC  menu";

            if (result.AuthorScore > 0)
            {
                string grade = result.Grade;
                _badgeText.Text = $"GRADE {grade} - {result.AuthorPercent}%";
                _badgeText.AddThemeColorOverride("font_color", GradeColor(grade));
            }
        }

        _replay.GrabFocus();
    }

    private static Color GradeColor(string grade) => grade switch
    {
        "S+" or "S" => Gold,
        "A" or "B" => Accent,
        "C" or "D" => new Color(0.72f, 0.78f, 0.9f, 1f),
        _ => Coral,
    };

    public override void _ExitTree()
    {
        _library?.Dispose();
        _library = null;
    }

    public override void _Process(double delta)
    {
        _frames = (int)Engine.GetProcessFrames();
        ScreenCapture.Try(this, _frames, "result");
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is InputEventKey key && key.Pressed && !key.Echo && key.Keycode == Key.Escape)
        {
            RunResult? result = Session.LastResult;

            if (result != null && result.IsValidation)
            {
                ReturnToEditor(result);
            }
            else
            {
                OnMenu();
            }
        }
    }

    private void OnReplay()
    {
        RunResult? result = Session.LastResult;

        if (result != null && result.IsValidation)
        {
            AcceptAuthorScore(result);
            return;
        }

        Session.Clear();

        if (result != null)
        {
            Session.SongPath = result.SongPath;
        }

        GetTree().ChangeSceneToFile("res://Scenes/Main.tscn");
    }

    private void AcceptAuthorScore(RunResult result)
    {
        string path = !string.IsNullOrEmpty(result.ChartPath)
            ? result.ChartPath
            : ChartStore.FindChartFile(result.Song) ?? string.Empty;

        if (!ChartStore.SetAuthorScore(path, result.AuthorScoreCandidate))
        {
            _perfection.Text = "COULD NOT SAVE AUTHOR SCORE";
            _perfection.AddThemeColorOverride("font_color", Coral);
            return;
        }

        Session.Clear();
        Session.SongPath = result.SongPath;
        Session.StartInEditor = true;
        Session.ChartPath = path;
        Session.EditorNotice = "author score saved: " +
            result.AuthorScoreCandidate.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);
        GetTree().ChangeSceneToFile("res://Scenes/Main.tscn");
    }

    private void ReturnToEditor(RunResult result)
    {
        Session.Clear();
        Session.SongPath = result.SongPath;
        Session.StartInEditor = true;
        Session.ChartPath = string.IsNullOrEmpty(result.ChartPath) ? null : result.ChartPath;
        GetTree().ChangeSceneToFile("res://Scenes/Main.tscn");
    }

    private void OnNext()
    {
        RunResult? result = Session.LastResult;

        if (result != null && result.IsValidation)
        {
            ReturnToEditor(result);
            return;
        }

        if (result == null || _library == null || _library.Count == 0)
        {
            OnMenu();
            return;
        }

        int index = -1;

        for (int i = 0; i < _library.Count; i++)
        {
            if (string.Equals(_library.Songs[i], result.SongPath, StringComparison.OrdinalIgnoreCase))
            {
                index = i;
                break;
            }
        }

        int next = index < 0 ? 0 : (index + 1) % _library.Count;

        Session.Clear();
        Session.SongPath = _library.Songs[next];

        GetTree().ChangeSceneToFile("res://Scenes/Main.tscn");
    }

    private void OnMenu()
    {
        Session.Clear();
        GetTree().ChangeSceneToFile("res://Scenes/Menu.tscn");
    }
}
