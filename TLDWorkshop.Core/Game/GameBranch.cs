namespace TLDWorkshop.Core.Game;

public enum GameBranch
{
	Stable,
	Beta,
}

public static class GameBranchExtensions
{
	// What to show a person about a Unity install. GameInstall.VersionName covers the Godot game as well.
	public static string DisplayName(this GameBranch branch) => branch switch
	{
		GameBranch.Stable => "Unity stable",
		GameBranch.Beta => "Unity beta",
		_ => branch.ToString(),
	};
}
