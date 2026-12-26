using Microsoft.Data.Sqlite;
using TLDWorkshop.Core.Install;
using TLDWorkshop.Core.Models;

namespace TLDWorkshop.Core.Discovery;

public sealed class ModInventory : IModInventory
{
	private readonly IInstallStore _store;
	private readonly IModsFolderScanner _scanner;
	private readonly ModsFolderLocator _modsFolder;
	private readonly Func<IModInstaller> _installer;

	// The installer needs the game to be found, so it is only asked for once there is something to adopt.
	public ModInventory(IInstallStore store, IModsFolderScanner scanner, ModsFolderLocator modsFolder, Func<IModInstaller> installer)
	{
		_store = store;
		_scanner = scanner;
		_modsFolder = modsFolder;
		_installer = installer;
	}

	public async Task<ModInventoryResult> LoadAsync(
		IReadOnlyList<ManifestModDto>? workshop,
		bool adopt = true,
		CancellationToken cancellationToken = default)
	{
		if (workshop is not null)
		{
			SaveListings(workshop);
		}

		IReadOnlyList<DetectedMod> found = Array.Empty<DetectedMod>();
		Dictionary<string, DetectedMod> local = new(StringComparer.OrdinalIgnoreCase);
		bool unreadable = false;

		try
		{
			string? folder = _modsFolder.Locate();

			if (folder is not null)
			{
				found = await _scanner.ScanAsync(folder, workshop, cancellationToken);

				if (adopt)
				{
					// Exact matches go first, because one workshop zip can account for several of the files.
					List<DetectedMod> candidates = [.. found, .. (await DescribeLocalAsync(folder, workshop, cancellationToken)).Values];

					if (await AdoptMatchesAsync(candidates, cancellationToken))
					{
						found = await _scanner.ScanAsync(folder, workshop, cancellationToken);
					}

					// Everything left over is the user's own file. Without the workshop's list it is taken over the same way, and recognised on a later load.
					if (await AdoptLocalAsync(found, cancellationToken))
					{
						found = await _scanner.ScanAsync(folder, workshop, cancellationToken);
					}
				}

				local = await DescribeLocalAsync(folder, workshop, cancellationToken);
			}
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException)
		{
			unreadable = true;
		}

		return new ModInventoryResult { Installed = ReadInstalled(), Local = local, Found = found, FolderUnreadable = unreadable };
	}

	// A local mod with several files is described by the first one the workshop recognises.
	private async Task<Dictionary<string, DetectedMod>> DescribeLocalAsync(string folder, IReadOnlyList<ManifestModDto>? workshop, CancellationToken cancellationToken)
	{
		Dictionary<string, DetectedMod> described = new(StringComparer.OrdinalIgnoreCase);

		foreach (InstalledMod mod in ReadInstalled().Where(mod => LocalPackage.IsLocal(mod.Slug)))
		{
			List<string> files = LocalPackage.LoadedFiles(_store, mod.Slug, folder);

			IReadOnlyList<DetectedMod> mods = await _scanner.DescribeAsync(folder, files, workshop, cancellationToken);

			if ((mods.FirstOrDefault(file => file.Listing is not null) ?? mods.FirstOrDefault()) is DetectedMod best)
			{
				described[mod.Slug] = best;
			}
		}

		return described;
	}

	private List<InstalledMod> ReadInstalled()
	{
		return _store.GetInstalledMods().Where(mod => !LoaderSlugs.IsLoader(mod.Slug)).ToList();
	}

	// Keeps the saved names and pictures current, and fills them in for mods installed before they were saved.
	private void SaveListings(IReadOnlyList<ManifestModDto> workshop)
	{
		Dictionary<string, ManifestModDto> bySlug = workshop.ToDictionary(listing => listing.Slug, StringComparer.OrdinalIgnoreCase);

		try
		{
			foreach (InstalledMod mod in ReadInstalled())
			{
				if (bySlug.TryGetValue(mod.Slug, out ManifestModDto? listing) && (listing.Name != mod.Name || listing.Thumbnail != mod.Thumbnail))
				{
					_store.SetListing(mod.Slug, listing.Name, listing.Thumbnail);
				}
			}
		}
		catch (SqliteException)
		{
			// Only the saved copy is out of date, and the next load tries again.
		}
	}

	// Starts tracking every mod that is exactly the workshop's file, because there is nothing to ask the user about one. Returns whether any were.
	private async Task<bool> AdoptMatchesAsync(IReadOnlyList<DetectedMod> candidates, CancellationToken cancellationToken)
	{
		List<DetectedMod> matches = candidates.Where(mod => mod.Match == DetectedModMatch.Identical && CoversLocalOwners(mod)).ToList();

		if (matches.Count == 0)
		{
			return false;
		}

		IModInstaller installer = _installer();
		bool any = false;

		foreach (DetectedMod mod in matches)
		{
			any |= await installer.AdoptAsync(mod.Listing!, mod.FileName, cancellationToken);
		}

		return any;
	}

	// A local mod holding files the workshop's package does not ship stays local, or two records would share the file.
	private bool CoversLocalOwners(DetectedMod mod)
	{
		HashSet<string> shipped = new(mod.Listing!.Version.File.InstalledFiles(mod.FileName).Select(file => file.Path), StringComparer.OrdinalIgnoreCase);

		return _store.GetOwners(mod.FileName)
			.All(owner => _store.GetFiles(owner.ModSlug).All(file => shipped.Contains(file.Path)));
	}

	private async Task<bool> AdoptLocalAsync(IReadOnlyList<DetectedMod> found, CancellationToken cancellationToken)
	{
		if (found.Count == 0)
		{
			return false;
		}

		IModInstaller installer = _installer();
		bool any = false;

		foreach (DetectedMod mod in found)
		{
			any |= await installer.AdoptLocalAsync(mod.FileName, mod.Name, mod.Version, cancellationToken);
		}

		return any;
	}
}
