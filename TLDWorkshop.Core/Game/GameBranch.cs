namespace TLDWorkshop.Core.Game;

public enum GameBranch
{
	Stable,
	Beta,
}

public static class GameBranchExtensions
{
	// What to show a person. Named for the engine, because the Godot game will not be a Steam branch of this one.
	public static string DisplayName(this GameBranch branch) => branch switch
	{
		GameBranch.Stable => "Unity stable",
		GameBranch.Beta => "Unity beta",
		_ => branch.ToString(),
	};
}
