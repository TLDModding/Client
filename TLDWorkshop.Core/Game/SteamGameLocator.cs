using System.Runtime.Versioning;
using Microsoft.Win32;

namespace TLDWorkshop.Core.Game;

public sealed class SteamGameLocator : IGameLocator
{
	private const string AppId = "1017180";
	private const string ExecutableFileName = "TheLongDrive.exe";
	private const string SteamAppsFolderName = "steamapps";
	private const string CommonFolderName = "common";
	private const string LibraryFoldersFileName = "libraryfolders.vdf";
	private const string ManifestFileName = "appmanifest_" + AppId + ".acf";
	private const string BetaBranchName = "beta";

	public GameInstall? Locate()
	{
		HashSet<string> visited = new(StringComparer.OrdinalIgnoreCase);

		foreach (string steamRoot in FindSteamRoots())
		{
			foreach (string library in FindLibraries(steamRoot))
			{
				// Several roots can resolve to the same library, for example through symlinks on Linux.
				if (!visited.Add(Path.GetFullPath(library)))
				{
					continue;
				}

				GameInstall? install = TryReadLibrary(library);

				if (install is not null)
				{
					return install;
				}
			}
		}

		return null;
	}

	private static IEnumerable<string> FindSteamRoots()
	{
		if (OperatingSystem.IsWindows())
		{
			foreach (string root in FindWindowsSteamRoots())
			{
				yield return root;
			}

			yield break;
		}

		string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

		// On Linux this resolves to XDG_DATA_HOME when it is set, otherwise ~/.local/share.
		yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Steam");
		yield return Path.Combine(home, ".steam", "steam");
		yield return Path.Combine(home, ".steam", "root");
		yield return Path.Combine(home, ".var", "app", "com.valvesoftware.Steam", ".local", "share", "Steam");
	}

	[SupportedOSPlatform("windows")]
	private static IEnumerable<string> FindWindowsSteamRoots()
	{
		string?[] candidates =
		{
			Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Wow6432Node\Valve\Steam", "InstallPath", null) as string,
			Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string,
			Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Valve\Steam", "InstallPath", null) as string,
		};

		foreach (string? candidate in candidates)
		{
			if (!string.IsNullOrWhiteSpace(candidate))
			{
				yield return candidate;
			}
		}
	}

	private static IEnumerable<string> FindLibraries(string steamRoot)
	{
		yield return steamRoot;

		VdfNode? folders = TryParseFile(Path.Combine(steamRoot, SteamAppsFolderName, LibraryFoldersFileName))?.Child("libraryfolders");

		if (folders is null)
		{
			yield break;
		}

		foreach (VdfNode entry in folders.Children)
		{
			// Older Steam versions listed each library as a bare numbered value, newer ones nest a path entry.
			string? path = entry.Value ?? entry.Child("path")?.Value;

			if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
			{
				yield return path;
			}
		}
	}

	private static GameInstall? TryReadLibrary(string library)
	{
		string steamApps = Path.Combine(library, SteamAppsFolderName);
		VdfNode? appState = TryParseFile(Path.Combine(steamApps, ManifestFileName))?.Child("AppState");
		string? installDirectory = appState?.Child("installdir")?.Value;

		if (installDirectory is null)
		{
			return null;
		}

		string gameDirectory = Path.Combine(steamApps, CommonFolderName, installDirectory);

		if (!File.Exists(Path.Combine(gameDirectory, ExecutableFileName)))
		{
			return null;
		}

		return CreateInstall(gameDirectory, appState);
	}

	private static VdfNode? TryReadManifestBeside(string gameDirectory)
	{
		string? commonDirectory = Path.GetDirectoryName(gameDirectory);

		// A game folder picked by hand may not be inside a Steam library at all, and then there is no manifest to read.
		if (commonDirectory is null || !string.Equals(Path.GetFileName(commonDirectory), CommonFolderName, StringComparison.OrdinalIgnoreCase))
		{
			return null;
		}

		string? steamApps = Path.GetDirectoryName(commonDirectory);

		if (steamApps is null)
		{
			return null;
		}

		return TryParseFile(Path.Combine(steamApps, ManifestFileName))?.Child("AppState");
	}

	private static GameInstall CreateInstall(string gameDirectory, VdfNode? appState)
	{
		GameEngine engine = GameEngineDetector.Detect(gameDirectory, ExecutableFileName);

		return new GameInstall
		{
			InstallDirectory = gameDirectory,
			Engine = engine,
			// Beta is the case that has to be detected, so a folder with no manifest to read is assumed to be stable.
			Branch = appState is null || engine == GameEngine.Godot ? GameBranch.Stable : DetectBranch(appState),
			BuildId = appState?.Child("buildid")?.Value,
		};
	}

	private static GameBranch DetectBranch(VdfNode appState)
	{
		// MountedConfig is preferred because it describes what is installed on disk, whereas UserConfig is the branch the user has selected.
		string? betaKey = appState.Child("MountedConfig")?.Child("BetaKey")?.Value
			?? appState.Child("UserConfig")?.Child("BetaKey")?.Value;

		if (!string.IsNullOrWhiteSpace(betaKey) && string.Equals(betaKey, BetaBranchName, StringComparison.OrdinalIgnoreCase))
			return GameBranch.Beta;
		return GameBranch.Stable;
	}

	private static VdfNode? TryParseFile(string path)
	{
		try
		{
			return File.Exists(path) ? VdfParser.Parse(File.ReadAllText(path)) : null;
		}
		catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
		{
			// Steam rewrites these files while it runs, so an unreadable one just means this candidate is skipped.
			return null;
		}
	}
}
