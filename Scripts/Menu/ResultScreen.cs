using System;
using Godot;
using SoundOfBullets.Audio;
using SoundOfBullets.Core;

namespace SoundOfBullets.Menu;

/// <summary>
/// Results screen shown when a track finishes: score, damage, hits and a few
/// buttons. All of the layout lives in <c>Scenes/Result.tscn</c>; this script only
/// fills it in and wires the buttons.
/// </summary>
public partial class ResultScreen : Control
{
    private Label _song = null!;
    private Label _score = null!;
    private Label _stats = null!;
    private Label _hint = null!;
    private Button _replay = null!;
    private Button _next = null!;
    private Button _menuButton = null!;

    private SongLibrary? _library;
    private int _frames;

    public override void _Ready()
    {
        _song = GetNode<Label>("Song");
        _score = GetNode<Label>("ScoreValue");
        _stats = GetNode<Label>("Stats");
        _hint = GetNode<Label>("Hint");
        _replay = GetNode<Button>("Buttons/Replay");
        _next = GetNode<Button>("Buttons/Next");
        _menuButton = GetNode<Button>("Buttons/Menu");

        RunResult? result = Session.LastResult;

        _replay.Pressed += OnReplay;
        _next.Pressed += OnNext;
        _menuButton.Pressed += OnMenu;

        if (result == null)
        {
            _song.Text = "no run to show";
            _score.Text = "0";
            _next.Disabled = true;
            _replay.GrabFocus();
            return;
        }

        var n = System.Globalization.CultureInfo.InvariantCulture;

        _song.Text = result.Song;
        _score.Text = result.Score.ToString("N0", n);

        string penalty = result.HitPenalty > 0 ? "-" + result.HitPenalty.ToString("N0", n) : "0";

        _stats.Text =
            "damage   " + result.DamagePoints.ToString("N0", n) + "\n" +
            "hits     " + result.Hits.ToString(n) + "   (" + penalty + ")\n" +
            "graze    " + result.GrazeCount.ToString(n) + "   (+" + result.Graze.ToString("N0", n) + ")\n" +
            "breaks   " + result.Breaks.ToString(n) + "\n" +
            "damage/s " + result.DamagePerSecond.ToString("N0", n);

        _library = new SongLibrary();
        _next.Disabled = _library.Count < 2;

        _hint.Text = "ENTER  play the focused button     ESC  menu";
        _replay.GrabFocus();
    }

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
            OnMenu();
        }
    }

    private void OnReplay()
    {
        RunResult? result = Session.LastResult;
        Session.Clear();

        if (result != null)
        {
            Session.SongPath = result.SongPath;
        }

        GetTree().ChangeSceneToFile("res://Scenes/Main.tscn");
    }

    private void OnNext()
    {
        RunResult? result = Session.LastResult;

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
