using TLDWorkshop.Core.Game;

namespace TLDWorkshop.Core.Settings;

// Where the client keeps its own files. None of these are settings, because users are not expected to move them.
public sealed class ClientPaths
{
	private const string GameAppId = "1017180";

	public ClientPaths(string dataFolder)
	{
		DataFolder = Path.GetFullPath(dataFolder);
	}

	public string DataFolder { get; }

	// Where Windows programs keep their settings, which is where the Godot game's own folder is.
	public string RoamingFolder { get; init; } = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

	// Unity's, which keeps its old name because it is from before there was more than one game version.
	public string StateDatabase => Path.Combine(DataFolder, "state.db");

	// Each game version has its own records, so the same mod can be installed for both.
	public string StateDatabaseFor(string target)
	{
		return target == GameTargets.UnityStable ? StateDatabase : Path.Combine(DataFolder, $"state-{target}.db");
	}

	public string BackupFolder => Path.Combine(DataFolder, "backups");

	// Programs the client downloads for itself.
	public string ToolsFolder => Path.Combine(DataFolder, "tools");

	public string SettingsFile => Path.Combine(DataFolder, "settings.json");

	public string ThumbnailFolder => Path.Combine(DataFolder, "thumbnails");

	// Held by the process that is handling install links, so a second launch hands its link over instead of running beside it.
	public string LinkHandlerLock => Path.Combine(DataFolder, "linkhandler.lock");

	public static ClientPaths ForCurrentUser()
	{
		// The data lives outside the install folder because an update replaces that folder, and the state database must outlive it.
		// On Linux this resolves to XDG_DATA_HOME when it is set, otherwise ~/.local/share.
		string root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

		return new ClientPaths(Path.Combine(root, OperatingSystem.IsWindows() ? "TLDWorkshopData" : "tldworkshop"));
	}

	// The mod loader writes this and lists every mod it has seen, whoever installed it.
	public static string LoaderManifestFile(string modsFolder)
	{
		return Path.Combine(modsFolder, "Loader", "Manifest.json");
	}

	public void EnsureDataFolder()
	{
		Directory.CreateDirectory(DataFolder);
	}

	// The Godot game's folder for saves and settings, which it calls user://.
	public string GodotUserFolder(string gameInstallDirectory)
	{
		if (OperatingSystem.IsWindows())
		{
			return Path.Combine(RoamingFolder, "TLD");
		}

		return Path.Combine(
			ProtonUserFolder(gameInstallDirectory) ?? throw new DirectoryNotFoundException($"'{gameInstallDirectory}' is not inside a Steam library."),
			"AppData", "Roaming", "TLD");
	}

	// Where the loader's own files go. For Unity that is the game itself.
	public string LoaderFolder(GameInstall game)
	{
		return game.Engine == GameEngine.Godot ? Path.Combine(GodotUserFolder(game.InstallDirectory), "modloader") : game.InstallDirectory;
	}

	// Returns null on Linux when no game is given, because the folder is inside the game's Proton prefix and that is found from the game.
	// On Windows, no game means Unity's folder.
	public string? ModsFolder(GameInstall? game)
	{
		if (game?.Engine == GameEngine.Godot)
		{
			return Path.Combine(GodotUserFolder(game.InstallDirectory), "mods");
		}

		if (OperatingSystem.IsWindows())
		{
			return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "TheLongDrive", "Mods");
		}

		string? user = game is null ? null : ProtonUserFolder(game.InstallDirectory);

		return user is null ? null : Path.Combine(user, "Documents", "TheLongDrive", "Mods");
	}

	private static string? ProtonUserFolder(string gameInstallDirectory)
	{
		// The game folder is <library>/steamapps/common/<game>, and its Proton prefix is in compatdata beside common.
		string? commonDirectory = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameInstallDirectory)));
		string? steamApps = commonDirectory is null ? null : Path.GetDirectoryName(commonDirectory);

		if (steamApps is null)
		{
			return null;
		}

		return Path.Combine(steamApps, "compatdata", GameAppId, "pfx", "drive_c", "users", "steamuser");
	}
}
