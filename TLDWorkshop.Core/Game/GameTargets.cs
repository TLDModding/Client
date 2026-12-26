namespace TLDWorkshop.Core.Game;

// The workshop's names for the game versions it serves mods and loaders for. Not Steam branches:
// GameBranch is what Steam says is installed, and a target is worked out from the install (see GameInstall.TargetKey).
public static class GameTargets
{
	public const string UnityStable = "unity-stable";

	public const string Godot = "godot";
}
