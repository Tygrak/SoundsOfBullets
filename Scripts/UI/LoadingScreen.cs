using System;
using Godot;

namespace SoundOfBullets.UI;

/// <summary>
/// Full-window loading overlay shown while a track is being decoded and analysed.
/// The layout lives in <c>Scenes/Main.tscn</c> under the <c>Loading</c> node; this
/// script only drives the song name, the stage text and the progress bar.
/// </summary>
public partial class LoadingScreen : CanvasLayer
{
    /// <summary>Width of the progress bar, in pixels (matches the scene).</summary>
    private const float BarWidth = 360f;

    private Label _song = null!;
    private Label _status = null!;
    private ColorRect _barFill = null!;

    public override void _Ready()
    {
        _song = GetNode<Label>("SongName");
        _status = GetNode<Label>("Status");
        _barFill = GetNode<ColorRect>("BarFill");
        Visible = false;
    }

    /// <summary>Shows the overlay and refreshes its text and progress bar.</summary>
    public void ShowTrack(string songName, string stage, float progress)
    {
        Visible = true;
        _song.Text = songName.ToUpperInvariant();
        float p = Mathf.Clamp(progress, 0f, 1f);
        _status.Text = $"{stage} {p * 100f:0}%";
        _barFill.Size = new Vector2(BarWidth * p, 6f);
    }

    public void HideScreen()
    {
        Visible = false;
    }
}
