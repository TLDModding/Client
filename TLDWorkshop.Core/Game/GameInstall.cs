namespace TLDWorkshop.Core.Game;

public sealed class GameInstall
{
	private const string DataFolderName = "TheLongDrive_Data";
	private const string ManagedFolderName = "Managed";
	private const string GameAssemblyFileName = "Assembly-CSharp.dll";

	public string InstallDirectory { get; init; } = string.Empty;

	public GameEngine Engine { get; init; }

	// Only means something for Unity. The Godot game is told apart by its files, whatever its Steam branch is called.
	public GameBranch Branch { get; init; }

	public string? BuildId { get; init; }

	// The workshop target to ask for mods and loaders.
	public string TargetKey => Engine == GameEngine.Godot ? GameTargets.Godot : GameTargets.UnityStable;

	// What to show a person.
	public string VersionName => Engine == GameEngine.Godot ? "Godot" : Branch.DisplayName();

	public string ExecutablePath => Path.Combine(InstallDirectory, "TheLongDrive.exe");

	public string ManagedDirectory => Path.Combine(InstallDirectory, DataFolderName, ManagedFolderName);

	public string GameAssemblyPath => Path.Combine(ManagedDirectory, GameAssemblyFileName);
}
