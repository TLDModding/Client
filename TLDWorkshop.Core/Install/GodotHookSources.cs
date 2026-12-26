using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using TLDWorkshop.Core.Api;
using TLDWorkshop.Core.Game;
using TLDWorkshop.Core.Settings;

namespace TLDWorkshop.Core.Install;

// Mods can hook the Godot game's own scripts, and the loader needs the source of a script for that, which the game does not ship.
// This decompiles the game once per version, and gives the loader only the scripts that the mods in the mods folder ask for.
public sealed class GodotHookSources
{
	private readonly GdreTool _gdre;
	private readonly string _gameExecutable;
	private readonly string _modsFolder;

	// The loader deletes and makes this one itself. It holds copies of game scripts, so it must not outlive the loader.
	private readonly string _hookPack;

	// The loader's hook_sources.gd reads these two.
	private readonly string _packPath;
	private readonly string _infoPath;

	// Every script of the game, kept so that installing another mod does not decompile it again.
	private readonly string _sourceRoot;

	public GodotHookSources(GdreTool gdre, ClientPaths paths, GameInstall game)
	{
		_gdre = gdre;
		_gameExecutable = game.ExecutablePath;
		_modsFolder = Path.Combine(paths.GodotUserFolder(game.InstallDirectory), "mods");

		string loaderFolder = paths.LoaderFolder(game);

		_hookPack = Path.Combine(loaderFolder, "mod-hooks.zip");
		_packPath = Path.Combine(loaderFolder, "sources.zip");
		_infoPath = Path.Combine(loaderFolder, "sources.json");
		_sourceRoot = Path.Combine(loaderFolder, "source");
	}

	// True after a game update, or when a mod with hooks was put in the mods folder by hand.
	public bool NeedsUpdate()
	{
		SortedSet<string> wanted = WantedScripts();

		if (wanted.Count == 0)
		{
			return false;
		}

		return ReadInfo() is not SourcesInfo info
			|| !info.IsFor(new FileInfo(_gameExecutable))
			|| !wanted.IsSubsetOf(info.Scripts.Concat(info.Missing));
	}

	public async Task UpdateAsync(IProgress<DownloadProgress>? progress = null, CancellationToken cancellationToken = default)
	{
		if (WantedScripts().Count > 0)
		{
			await DecompileAsync(progress, cancellationToken);
		}

		Rebuild();
	}

	// Called before a mod is installed, so one that cannot work is refused while nothing has been changed.
	public async Task PrepareAsync(string modZip, IProgress<DownloadProgress>? progress, CancellationToken cancellationToken)
	{
		IReadOnlyList<string> hooked = GodotPackage.ReadHookedScripts(modZip);

		if (hooked.Count == 0)
		{
			return;
		}

		await DecompileAsync(progress, cancellationToken);

		Dictionary<string, string> available = AvailableScripts();
		string? missing = hooked.FirstOrDefault(script => !available.ContainsKey(script));

		if (missing is not null)
		{
			throw new HookSourcesException($"This mod changes a part of the game that your version does not have ({missing}). It probably needs an update.");
		}
	}

	// Makes the loader's files match the mods folder, using only what is already decompiled.
	public void Rebuild()
	{
		SortedSet<string> wanted = WantedScripts();

		if (wanted.Count == 0)
		{
			// Mods can be in place before the loader is, and deleting from a folder that does not exist is an error.
			if (Directory.Exists(Path.GetDirectoryName(_infoPath)))
			{
				File.Delete(_infoPath);
				File.Delete(_packPath);
			}

			return;
		}

		// The game has been updated since. The loader notices that too, and NeedsUpdate reports it.
		if (!Directory.Exists(SourceFolder()))
		{
			return;
		}

		Dictionary<string, string> available = AvailableScripts();
		FileInfo game = new(_gameExecutable);

		SourcesInfo info = new()
		{
			ExeSize = game.Length,
			ExeModified = SourcesInfo.UnixTime(game),
			Scripts = wanted.Where(available.ContainsKey).ToList(),
			Missing = wanted.Where(script => !available.ContainsKey(script)).ToList(),
		};

		Directory.CreateDirectory(Path.GetDirectoryName(_packPath)!);

		// The loader ignores the zip without the info file, so that goes first and comes back last.
		File.Delete(_infoPath);

		using (FileStream stream = File.Create(_packPath))
		using (ZipArchive zip = new(stream, ZipArchiveMode.Create))
		{
			foreach (string script in info.Scripts)
			{
				string name = script[GodotPackage.ResourcePrefix.Length..];

				zip.CreateEntryFromFile(available[script], name);

				// The game's own remap file points at the compiled script, so it is replaced with one that points at the source.
				using StreamWriter remap = new(zip.CreateEntry(name + ".remap").Open());
				remap.Write($"[remap]\n\npath=\"{script}\"\n");
			}
		}

		File.WriteAllText(_infoPath, JsonSerializer.Serialize(info));
	}

	// For when the loader is removed. The mods stay, and setting the loader up again makes these again.
	public void Clear()
	{
		File.Delete(_infoPath);
		File.Delete(_packPath);
		File.Delete(_hookPack);

		if (Directory.Exists(_sourceRoot))
		{
			Directory.Delete(_sourceRoot, recursive: true);
		}
	}

	private async Task DecompileAsync(IProgress<DownloadProgress>? progress, CancellationToken cancellationToken)
	{
		string folder = SourceFolder();

		if (Directory.Exists(folder))
		{
			return;
		}

		string output = Path.Combine(Path.GetTempPath(), "tldw-" + Guid.NewGuid().ToString("N"));
		string partial = folder + ".partial";

		try
		{
			await _gdre.DecompileAsync(_gameExecutable, output, progress, cancellationToken);

			List<string> scripts = Directory.Exists(output) ? FindScripts(output).ToList() : [];

			if (scripts.Count == 0)
			{
				throw new HookSourcesException("No scripts could be read from the game. The client probably needs an update.");
			}

			// Everything there is from other versions of the game, or was left behind by a run that was stopped.
			if (Directory.Exists(_sourceRoot))
			{
				Directory.Delete(_sourceRoot, recursive: true);
			}

			foreach (string script in scripts)
			{
				string target = Path.Combine(partial, Path.GetRelativePath(output, script));
				Directory.CreateDirectory(Path.GetDirectoryName(target)!);
				File.Copy(script, target);
			}

			// The final name only ever belongs to a complete set.
			Directory.Move(partial, folder);
		}
		finally
		{
			try
			{
				if (Directory.Exists(output))
				{
					Directory.Delete(output, recursive: true);
				}
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				// It is only a temporary folder, so leaving it behind is harmless.
			}
		}
	}

	private string SourceFolder()
	{
		FileInfo game = new(_gameExecutable);

		return Path.Combine(_sourceRoot, $"{game.Length}-{SourcesInfo.UnixTime(game)}");
	}

	// By the path the game knows them by. Mods can only ask for what is in here, so nothing they list is ever used as a path itself.
	private Dictionary<string, string> AvailableScripts()
	{
		string folder = SourceFolder();

		return FindScripts(folder).ToDictionary(
			path => GodotPackage.ResourcePrefix + Path.GetRelativePath(folder, path).Replace('\\', '/'),
			StringComparer.Ordinal);
	}

	// The tool's own folders start with a dot, and hold other files than the game's.
	private static IEnumerable<string> FindScripts(string folder)
	{
		return Directory.EnumerateFiles(folder, "*.gd", SearchOption.AllDirectories)
			.Where(path => !Path.GetRelativePath(folder, path).StartsWith('.'));
	}

	private SortedSet<string> WantedScripts()
	{
		SortedSet<string> wanted = new(StringComparer.Ordinal);

		if (!Directory.Exists(_modsFolder))
		{
			return wanted;
		}

		foreach (string zip in Directory.EnumerateFiles(_modsFolder, "*.zip"))
		{
			try
			{
				wanted.UnionWith(GodotPackage.ReadHookedScripts(zip));
			}
			catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
			{
				// The loader can't read it either, and it must not stop the other mods from working.
			}
		}

		return wanted;
	}

	private SourcesInfo? ReadInfo()
	{
		try
		{
			return File.Exists(_infoPath) && File.Exists(_packPath) ? JsonSerializer.Deserialize<SourcesInfo>(File.ReadAllText(_infoPath)) : null;
		}
		catch (JsonException)
		{
			return null;
		}
	}

	private sealed record SourcesInfo
	{
		[JsonPropertyName("exe_size")]
		public long ExeSize { get; init; }

		// In whole seconds, because that is all Godot can see.
		[JsonPropertyName("exe_modified")]
		public long ExeModified { get; init; }

		[JsonPropertyName("scripts")]
		public IReadOnlyList<string> Scripts { get; init; } = [];

		// Asked for by a mod but not in the game, so they are not looked for again until the game changes.
		[JsonPropertyName("missing")]
		public IReadOnlyList<string> Missing { get; init; } = [];

		public static long UnixTime(FileInfo file) => new DateTimeOffset(file.LastWriteTimeUtc).ToUnixTimeSeconds();

		public bool IsFor(FileInfo game) => game.Exists && ExeSize == game.Length && ExeModified == UnixTime(game);
	}
}
