namespace TLDWorkshop.Core.Game;

// Hands each game to the patcher for its engine, so nothing that sets a game up has to know there are two.
public sealed class EnginePatcher : IGamePatcher, IGamePatchInspector
{
	private readonly IGamePatchInspector _unityInspector;
	private readonly IGamePatcher _unityPatcher;
	private readonly GodotPatcher _godot;

	public EnginePatcher(IGamePatchInspector unityInspector, IGamePatcher unityPatcher, GodotPatcher godot)
	{
		_unityInspector = unityInspector;
		_unityPatcher = unityPatcher;
		_godot = godot;
	}

	public PatchReport Inspect(GameInstall install) => IsGodot(install) ? _godot.Inspect(install) : _unityInspector.Inspect(install);

	public PatchReport Patch(GameInstall install) => IsGodot(install) ? _godot.Patch(install) : _unityPatcher.Patch(install);

	public PatchReport Unpatch(GameInstall install) => IsGodot(install) ? _godot.Unpatch(install) : _unityPatcher.Unpatch(install);

	private static bool IsGodot(GameInstall install) => install.Engine == GameEngine.Godot;
}
