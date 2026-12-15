using System.Globalization;
using Godot;
using SoundOfBullets.Core;

namespace SoundOfBullets.UI;

/// <summary>
/// Pause-style overlay shown when the player runs out of lives. Gameplay and the
/// audio are paused underneath; holding R restarts the run, Enter continues from
/// here for 50% of the current score.
/// </summary>
public partial class DeathScreen : CanvasLayer
{
    private Label _detail = null!;

    public override void _Ready()
    {
        _detail = GetNode<Label>("Panel/Detail");
        Visible = false;
    }

    public void ShowScreen(int currentScore, int continuePenalty)
    {
        var n = CultureInfo.InvariantCulture;
        Visible = true;
        _detail.Text =
            $"ENTER to continue: restores {Constants.PlayerStartLives} lives\n" +
            $"and costs 50% of your score (-{continuePenalty.ToString("N0", n)} of {currentScore.ToString("N0", n)})";
    }

    public void HideScreen()
    {
        Visible = false;
    }
}
