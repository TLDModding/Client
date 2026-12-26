using System.Text;
using TLDWorkshop.Core.Settings;

namespace TLDWorkshop.Core.Game;

// The Godot game's version of patching: the game itself is never changed, only the settings file that tells it what to load first.
public sealed class GodotPatcher : IGamePatcher, IGamePatchInspector
{
	private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

	private readonly ClientPaths _paths;

	public GodotPatcher(ClientPaths paths)
	{
		_paths = paths;
	}

	public PatchReport Inspect(GameInstall install)
	{
		return new PatchReport
		{
			Branch = install.Branch,
			State = GodotOverrideFile.Read(ReadText(OverrideFile(install))),
			LoaderPresent = File.Exists(Path.Combine(_paths.LoaderFolder(install), "godot-mod-loader.zip")),
		};
	}

	public PatchReport Patch(GameInstall install)
	{
		string bootstrap = Path.Combine(_paths.LoaderFolder(install), "bootstrap.gd");

		// The game would still start without it, but no mods would load and nothing would say why.
		if (!File.Exists(bootstrap))
		{
			throw new GamePatchException($"The loader's bootstrap.gd is not in '{Path.GetDirectoryName(bootstrap)}'. Install the loader before patching.");
		}

		if (_paths.ModsFolder(install) is string mods)
		{
			Directory.CreateDirectory(mods);
		}

		return Edit(install, GodotOverrideFile.Add);
	}

	public PatchReport Unpatch(GameInstall install)
	{
		return Edit(install, GodotOverrideFile.Remove);
	}

	private PatchReport Edit(GameInstall install, Func<string, string> change)
	{
		string path = OverrideFile(install);
		string before = ReadText(path);
		string after = change(before);

		if (after != before)
		{
			Directory.CreateDirectory(Path.GetDirectoryName(path)!);

			if (after.Length == 0)
			{
				File.Delete(path);
			}
			else
			{
				// Written beside it and then swapped in, so a failure part way through cannot lose the game's settings.
				string temporary = path + ".tldw";
				File.WriteAllText(temporary, after, Utf8);
				File.Move(temporary, path, overwrite: true);
			}
		}

		return Inspect(install);
	}

	private static string ReadText(string path)
	{
		return File.Exists(path) ? File.ReadAllText(path) : string.Empty;
	}

	private string OverrideFile(GameInstall install)
	{
		return Path.Combine(_paths.GodotUserFolder(install.InstallDirectory), "override.cfg");
	}
}
