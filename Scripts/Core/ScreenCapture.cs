using Godot;

namespace SoundOfBullets.Core;

/// <summary>
/// Shared frame-capture helper so both the menu and the game can honour
/// <c>SOB_CAPTURE</c> (the window is expected to be parked off-screen).
/// </summary>
public static class ScreenCapture
{
    /// <summary>Saves the viewport under <paramref name="name"/> in <c>user://</c>.</summary>
    public static bool Save(Node node, string name)
    {
        if (DisplayServer.GetName() == "headless")
        {
            GD.Print("capture: skipped (headless has no framebuffer; run with --position to keep it off-screen)");
            return false;
        }

        Image image = node.GetViewport().GetTexture().GetImage();

        if (image == null || image.IsEmpty())
        {
            GD.PrintErr("capture: viewport texture was empty");
            return false;
        }

        string path = $"user://{name}.png";
        image.SavePng(path);
        GD.Print($"captured {name} -> {ProjectSettings.GlobalizePath(path)}");
        return true;
    }

    /// <summary>Frames seen by the caller, so each scene keeps its own count.</summary>
    public static void Try(Node node, int frame, string tag)
    {
        if (!DebugFlags.CaptureFrames.Contains(frame))
        {
            return;
        }

        Save(node, DebugFlags.CaptureFrames.Count > 1 ? $"capture_{frame}" : "capture");
    }
}
