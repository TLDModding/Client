namespace TLDWorkshop.Core.Game;

public sealed class GameInstall
{
	private const string DataFolderName = "TheLongDrive_Data";
	private const string ManagedFolderName = "Managed";
	private const string GameAssemblyFileName = "Assembly-CSharp.dll";

	public string InstallDirectory { get; init; } = string.Empty;

	public GameBranch Branch { get; init; }

	public string? BuildId { get; init; }

	// The workshop target to ask for mods and loaders. The one place to teach the client about the Godot
	// game, once its install can be told apart (its files, or its Steam branch name).
	public string TargetKey => GameTargets.UnityStable;

	public string ManagedDirectory => Path.Combine(InstallDirectory, DataFolderName, ManagedFolderName);

	public string GameAssemblyPath => Path.Combine(ManagedDirectory, GameAssemblyFileName);
}
