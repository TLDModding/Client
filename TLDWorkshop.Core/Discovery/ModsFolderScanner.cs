using System.Collections.Concurrent;
using TLDWorkshop.Core.Install;
using TLDWorkshop.Core.Models;
using TLDWorkshop.Core.Settings;

namespace TLDWorkshop.Core.Discovery;

public sealed class ModsFolderScanner : IModsFolderScanner
{
	private readonly IInstallStore _store;

	// The screen scans every time it is shown, and the mods folder can hold files of tens of megabytes, so a file is only hashed again once it has changed.
	private readonly ConcurrentDictionary<string, CachedHash> _hashes = new(StringComparer.OrdinalIgnoreCase);

	private readonly Func<bool> _isGodot;

	// The Godot loader takes zips where the Unity one takes dlls.
	public ModsFolderScanner(IInstallStore store, Func<bool> isGodot)
	{
		_isGodot = isGodot;
		_store = store;
	}

	public async Task<IReadOnlyList<DetectedMod>> ScanAsync(
		string modsFolder,
		IReadOnlyList<ManifestModDto>? workshop,
		CancellationToken cancellationToken = default)
	{
		if (!Directory.Exists(modsFolder))
		{
			return Array.Empty<DetectedMod>();
		}

		HashSet<string> owned = OwnedPaths();

		// The folder is what decides what exists, because the manifest is only written when the loader runs and so lags behind a mod that was just copied in.
		// Only the top level is looked at, because that is where the loader looks, and an extracted zip keeps its own folders beside its dll.
		List<string> files = Directory.EnumerateFiles(modsFolder, _isGodot() ? "*.zip" : "*.dll", SearchOption.TopDirectoryOnly)
			.Where(path => !owned.Contains(Path.GetFileName(path)) && (!GodotPackage.IsZip(path) || GodotPackage.ReadInfo(path) is not null))
			.Select(path => Path.GetFileName(path))
			.Order(StringComparer.OrdinalIgnoreCase)
			.ToList();

		return await DescribeAsync(modsFolder, files, workshop, cancellationToken);
	}

	public async Task<IReadOnlyList<DetectedMod>> DescribeAsync(
		string modsFolder,
		IReadOnlyList<string> fileNames,
		IReadOnlyList<ManifestModDto>? workshop,
		CancellationToken cancellationToken = default)
	{
		Dictionary<string, LoaderManifestEntry> loaderEntries = new(StringComparer.OrdinalIgnoreCase);

		foreach (LoaderManifestEntry entry in LoaderManifestReader.Read(ClientPaths.LoaderManifestFile(modsFolder)))
		{
			loaderEntries.TryAdd(entry.FileName, entry);
		}

		List<DetectedMod> detected = new();

		foreach (string fileName in fileNames)
		{
			cancellationToken.ThrowIfCancellationRequested();

			loaderEntries.TryGetValue(fileName, out LoaderManifestEntry? entry);

			GodotModInfo? godot = GodotPackage.IsZip(fileName) ? GodotPackage.ReadInfo(Path.Combine(modsFolder, fileName)) : null;

			ManifestModDto? listing = workshop is null ? null
				: godot is not null ? FindGodotListing(godot.Id, workshop)
				: FindListing(fileName, entry, workshop);
			DetectedModMatch match = listing is null
				? DetectedModMatch.NotInWorkshop
				: await CompareAsync(modsFolder, fileName, listing, cancellationToken);

			detected.Add(new DetectedMod
			{
				FileName = fileName,
				Name = godot?.Name ?? entry?.Name,
				Author = godot?.Author ?? entry?.Author,
				Version = godot?.Version ?? entry?.Version,
				Listing = listing,
				Match = match,
			});
		}

		return detected;
	}

	// Paths in the store are relative to the Mods folder with forward slashes, and a top level file is just its name.
	private HashSet<string> OwnedPaths()
	{
		HashSet<string> owned = new(StringComparer.OrdinalIgnoreCase);

		foreach (InstalledMod mod in _store.GetInstalledMods())
		{
			foreach (InstalledFile file in _store.GetFiles(mod.Slug))
			{
				owned.Add(file.Path);
			}
		}

		return owned;
	}

	// The loader knows a mod by its folder in the zip, so the zip's own name does not matter.
	private static ManifestModDto? FindGodotListing(string id, IReadOnlyList<ManifestModDto> workshop)
	{
		List<ManifestModDto> matches = workshop
			.Where(listing => listing.Version.File.Contents is { } contents && GodotPackage.FindId(contents.Select(file => file.Path)) == id)
			.Take(2)
			.ToList();

		return matches.Count == 1 ? matches[0] : null;
	}

	// The mod's own file name is the strongest clue, then where the old workshop got it from, then its name. A clue that points at more than one mod is skipped rather than guessed at.
	private static ManifestModDto? FindListing(string fileName, LoaderManifestEntry? entry, IReadOnlyList<ManifestModDto> workshop)
	{
		// For a zip this is the dll inside it.
		List<ManifestModDto> byDllName = workshop
			.Where(listing => listing.Version.File.InstalledFiles(listing.Version.File.Name).Any(file => NameEquals(file.Path, fileName)))
			.ToList();

		if (byDllName.Count == 1)
		{
			return byDllName[0];
		}

		// A zip may not name its dll after anything, but the old workshop's link ends in the zip's name, and so does the workshop's own file name.
		string? linkedName = LinkFileName(entry?.WorkshopLink);

		if (linkedName is not null)
		{
			List<ManifestModDto> byLink = workshop.Where(listing => NameEquals(listing.Version.File.Name, linkedName)).ToList();

			if (byLink.Count == 1)
			{
				return byLink[0];
			}
		}

		if (entry?.Name is not null)
		{
			List<ManifestModDto> byName = workshop.Where(listing => NameEquals(listing.Name, entry.Name)).ToList();

			if (byName.Count == 1)
			{
				return byName[0];
			}
		}

		return null;
	}

	private async Task<DetectedModMatch> CompareAsync(string modsFolder, string fileName, ManifestModDto listing, CancellationToken cancellationToken)
	{
		// The loader's version is no use here, because it disagrees with the workshop's even for identical files.
		IReadOnlyList<PackageFileDto> files = listing.Version.File.InstalledFiles(fileName);

		// The dll that led here has to be one of them, or the match says nothing about it.
		if (!files.Any(file => NameEquals(file.Path, fileName)))
		{
			return DetectedModMatch.Different;
		}

		foreach (PackageFileDto file in files)
		{
			string path = Path.Combine(modsFolder, file.Path);

			if (!File.Exists(path) || !NameEquals(await HashAsync(path, cancellationToken), file.Sha256))
			{
				return DetectedModMatch.Different;
			}
		}

		return DetectedModMatch.Identical;
	}

	private async Task<string> HashAsync(string path, CancellationToken cancellationToken)
	{
		FileInfo info = new(path);

		if (_hashes.TryGetValue(path, out CachedHash? cached) && cached.Length == info.Length && cached.Modified == info.LastWriteTimeUtc)
		{
			return cached.Hash;
		}

		string hash = await FileHasher.Sha256Async(path, cancellationToken);
		_hashes[path] = new CachedHash(info.Length, info.LastWriteTimeUtc, hash);

		return hash;
	}

	private static string? LinkFileName(string? link)
	{
		if (link is null || !Uri.TryCreate(link, UriKind.Absolute, out Uri? uri))
		{
			return null;
		}

		string name = Path.GetFileName(Uri.UnescapeDataString(uri.AbsolutePath));

		return name.Length == 0 ? null : name;
	}

	private static bool NameEquals(string first, string second)
	{
		return string.Equals(first, second, StringComparison.OrdinalIgnoreCase);
	}

	private sealed record CachedHash(long Length, DateTime Modified, string Hash);
}
