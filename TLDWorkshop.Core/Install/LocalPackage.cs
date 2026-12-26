using System.IO.Compression;
using TLDWorkshop.Core.Models;

namespace TLDWorkshop.Core.Install;

// A mod file from the user's own disk, such as one shared outside the workshop.
public sealed record LocalPackage
{
	// A workshop slug never contains a colon, so a local mod can never be mistaken for a workshop one.
	private const string SlugPrefix = "local:";

	public required string Path { get; init; }

	public required string Name { get; init; }

	public required PackageType PackageType { get; init; }

	// Set when the file is byte for byte a workshop mod's current package, which is then installed as that mod.
	public ManifestModDto? Listing { get; init; }

	// Whether it is for the Godot game rather than the Unity one.
	public bool IsGodot { get; init; }

	public string Slug => SlugFor(Name);

	internal static string SlugFor(string name) => SlugPrefix + name;

	public static bool IsLocal(string slug) => slug.StartsWith(SlugPrefix, StringComparison.OrdinalIgnoreCase);

	// The tracked files the loader would load, which are what a local mod can be recognised by.
	internal static List<string> LoadedFiles(IInstallStore store, string slug, string modsFolder)
	{
		List<string> paths = store.GetFiles(slug).Select(file => file.Path).ToList();

		return paths
			.Where(path => !path.Contains('/') && File.Exists(System.IO.Path.Combine(modsFolder, path)))
			// A Godot mod is one zip. A zip among other files is only something a Unity mod brought with it.
			.Where(path => path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || (paths.Count == 1 && GodotPackage.IsZip(path)))
			.ToList();
	}

	// Looks at the file without installing anything, so one that cannot be installed is refused before the user is asked about it.
	// Throws InvalidDataException if it is not a dll or a zip laid out in a way that can be installed.
	public static async Task<LocalPackage> ReadAsync(string path, IReadOnlyList<ManifestModDto>? workshop, CancellationToken cancellationToken = default)
	{
		string fileName = System.IO.Path.GetFileName(path);
		string extension = System.IO.Path.GetExtension(path);
		PackageType type;

		if (string.Equals(extension, ".dll", StringComparison.OrdinalIgnoreCase))
		{
			type = PackageType.Dll;
		}
		else if (string.Equals(extension, ".zip", StringComparison.OrdinalIgnoreCase))
		{
			type = PackageType.Zip;
		}
		else
		{
			throw new InvalidDataException($"'{fileName}' is not a mod. Only .dll and .zip files can be installed.");
		}

		string hash = await FileHasher.Sha256Async(path, cancellationToken);

		ManifestModDto? listing = workshop?.FirstOrDefault(mod =>
			mod.Version.File.PackageType == type && string.Equals(mod.Version.File.Sha256, hash, StringComparison.OrdinalIgnoreCase));

		bool isGodot = false;

		if (listing is null && type == PackageType.Zip)
		{
			using ZipArchive archive = ZipFile.OpenRead(path);

			List<string> entries = archive.Entries
				.Where(entry => !string.IsNullOrEmpty(entry.Name))
				.Select(entry => entry.FullName.Replace('\\', '/'))
				.ToList();

			isGodot = GodotPackage.Is(entries);

			if (!isGodot && GodotPackage.IsWrapped(entries))
			{
				throw new InvalidDataException($"'{fileName}' has its mods-unpacked folder inside another folder. It has to be at the top of the zip.");
			}

			if (!isGodot && WrapperLength(entries) is null)
			{
				throw new InvalidDataException($"Could not tell how '{fileName}' should be installed, because no .dll is at the top of it. Extract it into your Mods folder by hand.");
			}
		}

		return new LocalPackage
		{
			Path = path,
			Name = System.IO.Path.GetFileNameWithoutExtension(path),
			PackageType = type,
			Listing = listing,
			IsGodot = isGodot,
		};
	}

	// Left behind by macOS when it makes a zip, and never part of the mod.
	internal static bool IsJunk(string entry) => entry.StartsWith("__MACOSX/", StringComparison.Ordinal);

	// Zips are often wrapped in a folder, such as the mod's name or Mods. The loader only looks at the top of the Mods folder, so those are skipped.
	// Returns how much of every path to cut off to bring a dll to the top, or null if no amount does.
	internal static int? WrapperLength(IEnumerable<string> entries)
	{
		List<string> paths = entries.Where(entry => !IsJunk(entry)).ToList();
		int length = 0;

		while (paths.Count > 0)
		{
			List<string> rest = paths.Select(path => path[length..]).ToList();

			if (rest.Any(path => !path.Contains('/') && path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)))
			{
				return length;
			}

			int slash = rest[0].IndexOf('/');

			// Only a folder that holds everything is a wrapper.
			if (slash < 0 || !rest.All(path => path.StartsWith(rest[0][..(slash + 1)], StringComparison.OrdinalIgnoreCase)))
			{
				return null;
			}

			length += slash + 1;
		}

		return null;
	}
}
