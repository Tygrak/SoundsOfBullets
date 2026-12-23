using System;
using Godot;
using SoundOfBullets.Audio;
using SoundOfBullets.Core;
using SoundOfBullets.Game;

namespace SoundOfBullets.UI;

/// <summary>
/// Esc menu: pauses the run, silences nothing, and exposes the options panel
/// (volumes + rebinding) plus resume / restart / back to menu.
///
/// The layout lives in <c>Scenes/Main.tscn</c> under the <c>PauseMenu</c> node.
/// </summary>
public partial class PauseMenu : CanvasLayer
{
    private GameRoot _game = null!;
    private Control _root = null!;
    private Button _resume = null!;
    private Button _restart = null!;
    private Button _editChart = null!;
    private Button _menuButton = null!;
    private Button _quitButton = null!;

    public bool IsOpen { get; private set; }

    public void Bind(GameRoot game)
    {
        _game = game;
    }

    public override void _Ready()
    {
        _root = GetNode<Control>("Root");
        _resume = GetNode<Button>("Root/Buttons/Resume");
        _restart = GetNode<Button>("Root/Buttons/Restart");
        _editChart = GetNode<Button>("Root/Buttons/EditChart");
        _menuButton = GetNode<Button>("Root/Buttons/Menu");
        _quitButton = GetNode<Button>("Root/Buttons/QuitGame");

        _resume.Pressed += Close;
        _restart.Pressed += OnRestart;
        _editChart.Pressed += OnEditChart;
        _menuButton.Pressed += OnMenu;
        _quitButton.Pressed += () => GetTree().Quit();

        _root.Visible = false;
        Visible = false;
    }

    public void Open()
    {
        if (IsOpen)
        {
            return;
        }

        IsOpen = true;
        Visible = true;
        _root.Visible = true;
        _game.Music?.SetPaused(true);
        _resume.GrabFocus();
    }

    public void Close()
    {
        if (!IsOpen)
        {
            return;
        }

        IsOpen = false;
        Visible = false;
        _root.Visible = false;
        _game.Music?.SetPaused(false);
    }

    private void OnEditChart()
    {
        if (!_game.Music.HasChart)
        {
            return;
        }

        // Close() clears the pause state properly (the editor owns it from here);
        // leaving it set would keep the audio paused when the editor tries to play.
        Close();
        _game.Editor.Open();
    }

    private void OnRestart()
    {
        Close();
        _game.RestartRun();
    }

    private void OnMenu()
    {
        Session.Clear();
        GetTree().ChangeSceneToFile("res://Scenes/Menu.tscn");
    }
}
