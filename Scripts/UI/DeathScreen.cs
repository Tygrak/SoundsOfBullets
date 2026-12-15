using Godot;

namespace SoundOfBullets.UI;

/// <summary>
/// Pause-style overlay shown when the player runs out of lives. Gameplay and the
/// audio are paused underneath; holding R restarts the run, Enter continues from
/// here for 50% of the current score, and Escape exits back to the main menu.
/// </summary>
public partial class DeathScreen : CanvasLayer
{
    public override void _Ready()
    {
        Visible = false;
    }

    public void ShowScreen()
    {
        Visible = true;
    }

    public void HideScreen()
    {
        Visible = false;
    }
}
