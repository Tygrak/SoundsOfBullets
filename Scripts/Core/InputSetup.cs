using Godot;

namespace SoundOfBullets.Core;

/// <summary>
/// Kept as the single entry point that makes sure the input map exists; the actual
/// defaults and any saved rebinds are owned by <see cref="GameSettings"/>.
/// </summary>
public static class InputSetup
{
    public static void Ensure() => GameSettings.EnsureLoaded();
}
