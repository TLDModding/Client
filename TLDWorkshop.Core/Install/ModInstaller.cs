using System.IO.Compression;
using TLDWorkshop.Core.Api;
using TLDWorkshop.Core.Discovery;
using TLDWorkshop.Core.Game;
using TLDWorkshop.Core.Models;

namespace TLDWorkshop.Core.Install;

public sealed class ModInstaller : IModInstaller
{
	private readonly IWorkshopApiClient _api;
	private readonly IInstallStore _store;
	private readonly IUserPrompter _prompter;
	private readonly string _modsFolder;
	private readonly IGameProcess? _game;
	private readonly ITargetProvider? _targets;
	private readonly GodotHookSources? _hooks;

	public ModInstaller(IWorkshopApiClient api, IInstallStore store, IUserPrompter prompter, string modsFolder, IGameProcess? game = null, ITargetProvider? targets = null, GodotHookSources? hooks = null)
	{
		// Only given for the Godot game's mods.
		_hooks = hooks;
		_targets = targets;
		// Left out by the loader installer, because setup has already checked by the time it gets there.
		_game = game;
		_api = api;
		_store = store;
		_prompter = prompter;
		_modsFolder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(modsFolder));
	}

	public IReadOnlyList<InstalledMod> GetInstalledMods()
	{
		// Loader packages are tracked like mods so they get the same ownership and conflict handling, but the user did not install them as mods.
		return _store.GetInstalledMods().Where(mod => !LoaderSlugs.IsLoader(mod.Slug)).ToList();
	}

	public Task<InstallResult> InstallAsync(
		string slug,
		string? version = null,
		IProgress<OperationProgress>? progress = null,
		CancellationToken cancellationToken = default)
	{
		return InstallCoreAsync(slug, version, keepDependencyFlag: false, progress, cancellationToken);
	}

	public Task<InstallResult> UpdateAsync(
		string slug,
		string? version = null,
		IProgress<OperationProgress>? progress = null,
		CancellationToken cancellationToken = default)
	{
		return InstallCoreAsync(slug, version, keepDependencyFlag: true, progress, cancellationToken);
	}

	public async Task<bool> AdoptAsync(ManifestModDto listing, string fileName, CancellationToken cancellationToken = default)
	{
		// The name becomes a path inside the Mods folder, so it must be a plain file name.
		if (fileName != Path.GetFileName(fileName) || _store.GetInstalledMod(listing.Slug) is not null)
		{
			return false;
		}

		FileDto workshopFile = listing.Version.File;
		IReadOnlyList<PackageFileDto> expected = workshopFile.InstalledFiles(fileName);

		if (!expected.Any(file => string.Equals(file.Path, fileName, StringComparison.OrdinalIgnoreCase)))
		{
			return false;
		}

		List<InstalledFile> files = new();
		string root = Path.GetFullPath(_modsFolder) + Path.DirectorySeparatorChar;

		foreach (PackageFileDto file in expected)
		{
			string target = Path.GetFullPath(TargetPath(file.Path));

			// Uninstalling deletes what is recorded here, so a path leading outside the Mods folder is never recorded.
			if (!target.StartsWith(root, StringComparison.Ordinal) || !File.Exists(target))
			{
				return false;
			}

			// Checked again here and not trusted from the scan, because the file may have been changed since.
			string hash = await FileHasher.Sha256Async(target, cancellationToken);

			if (!string.Equals(hash, file.Sha256, StringComparison.OrdinalIgnoreCase))
			{
				return false;
			}

			files.Add(new InstalledFile { Path = file.Path, ModSlug = listing.Slug, Sha256 = hash });
		}

		InstalledMod record = new()
		{
			Slug = listing.Slug,
			Name = listing.Name,
			Thumbnail = listing.Thumbnail,
			Version = listing.Version.Version,
			PackageType = workshopFile.PackageType,
			Target = _targets?.Current,

			// When the file was written is the closest thing to when the user installed it.
			InstalledAt = new DateTimeOffset(File.GetLastWriteTimeUtc(TargetPath(fileName)), TimeSpan.Zero),
		};

		_store.RecordInstall(record, files, listing.Dependencies);
		RemoveReplacedMods(record.Slug, files.Select(file => file.Path));

		return true;
	}

	public async Task<bool> AdoptLocalAsync(string fileName, string? name, string? version, CancellationToken cancellationToken = default)
	{
		string target = TargetPath(fileName);

		if (fileName != Path.GetFileName(fileName) || !File.Exists(target) || _store.GetOwners(fileName).Count > 0)
		{
			return false;
		}

		// The same slug a dropped copy of this file would get, so dropping a newer one later replaces it.
		string stem = Path.GetFileNameWithoutExtension(fileName);
		string slug = LocalPackage.SlugFor(stem);

		// A zip of the same name may hold the slug already, and its record must not be replaced.
		if (_store.GetInstalledMod(slug) is not null)
		{
			slug = LocalPackage.SlugFor(fileName);
		}

		InstalledMod record = new()
		{
			Slug = slug,
			Name = name ?? stem,
			Version = version ?? string.Empty,
			PackageType = GodotPackage.IsZip(fileName) ? PackageType.Zip : PackageType.Dll,
			Target = _targets?.Current,
			InstalledAt = new DateTimeOffset(File.GetLastWriteTimeUtc(target), TimeSpan.Zero),
		};

		string hash = await FileHasher.Sha256Async(target, cancellationToken);

		_store.RecordInstall(record, [new InstalledFile { Path = fileName, ModSlug = slug, Sha256 = hash }], []);

		return true;
	}

	public async Task<InstalledMod> InstallLocalAsync(LocalPackage package, CancellationToken cancellationToken = default)
	{
		_game?.ThrowIfRunning();

		string fileName = Path.GetFileName(package.Path);
		string workFolder = Path.Combine(Path.GetTempPath(), "tldw-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(workFolder);

		try
		{
			// Copied first, so what is hashed is what gets installed, even if the file is changed or is already in the Mods folder.
			string copyPath = Path.Combine(workFolder, "source", fileName);
			Directory.CreateDirectory(Path.GetDirectoryName(copyPath)!);
			File.Copy(package.Path, copyPath);

			string hash = await FileHasher.Sha256Async(copyPath, cancellationToken);
			FileDto file = new() { Url = string.Empty, Name = fileName, PackageType = package.PackageType, Size = new FileInfo(copyPath).Length, Sha256 = hash };

			(List<PlannedFile> staged, bool isGodot) = await StageAsync(file, fileName, copyPath, Path.Combine(workFolder, "staged"), cancellationToken);
			RequireTarget(isGodot);

			if (package.PackageType == PackageType.Zip && !isGodot)
			{
				int wrapper = LocalPackage.WrapperLength(staged.Select(f => f.RelativePath))
					?? throw new InvalidDataException($"No .dll is at the top of '{fileName}'.");

				staged = staged
					.Where(f => !LocalPackage.IsJunk(f.RelativePath))
					.Select(f => f with { RelativePath = f.RelativePath[wrapper..] })
					.ToList();
			}

			InstalledMod record = new()
			{
				Slug = package.Slug,
				Name = package.Name,

				// A file from disk says nothing reliable about its version.
				Version = string.Empty,
				PackageType = package.PackageType,
				InstalledAt = DateTimeOffset.UtcNow,
				Target = _targets?.Current,
			};

			await CommitAsync(record, staged, [], workFolder, null, cancellationToken);

			return record;
		}
		finally
		{
			TryDeleteFolder(workFolder);
		}
	}

	private async Task<InstallResult> InstallCoreAsync(
		string slug,
		string? version,
		bool keepDependencyFlag,
		IProgress<OperationProgress>? progress,
		CancellationToken cancellationToken)
	{
		_game?.ThrowIfRunning();

		ModDetailsDto details = await _api.GetModAsync(slug, cancellationToken) ?? throw new ModNotFoundException(slug, null);
		VersionDto versionInfo = await ResolveVersionAsync(details, version, cancellationToken);

		// Everything that needs installing is worked out and approved first, before anything is downloaded or written.
		List<ModDetailsDto> missing = await ResolveMissingDependenciesAsync(details, cancellationToken);

		if (missing.Count > 0)
		{
			DependencyInstallRequest request = new()
			{
				ModSlug = details.Slug,
				ModName = details.Name,
				Dependencies = missing.Select(m => new DependencyDto { Slug = m.Slug, Name = m.Name }).ToList(),
			};

			if (await _prompter.ResolveDependencyInstallAsync(request, cancellationToken) == DependencyInstallChoice.Cancel)
			{
				throw new InstallCancelledException();
			}
		}

		// The mod itself is the last step, after every dependency it needs.
		int stepCount = missing.Count + 1;

		List<InstalledMod> installedDependencies = new();
		string current = details.Slug;

		try
		{
			foreach (ModDetailsDto dependency in missing)
			{
				current = dependency.Slug;

				StepProgress? dependencyStep = StepProgress.Start(progress, "Installing " + dependency.Name, installedDependencies.Count + 1, stepCount);
				installedDependencies.Add(await InstallVersionAsync(dependency, dependency.Version, isDependency: true, dependencyStep, cancellationToken));
			}

			current = details.Slug;

			StepProgress? modStep = StepProgress.Start(progress, "Installing " + details.Name, stepCount, stepCount);

			// An update is not the user asking for the mod, so a mod that was only ever installed as a dependency stays one.
			bool isDependency = keepDependencyFlag && _store.GetInstalledMod(details.Slug)?.IsDependency == true;

			InstalledMod mod = await InstallVersionAsync(details, versionInfo, isDependency, modStep, cancellationToken);

			return new InstallResult { Mod = mod, Dependencies = installedDependencies };
		}
		catch (Exception ex) when (installedDependencies.Count > 0)
		{
			// Dependencies installed so far are valid on their own and stay, so the caller is told exactly what state things are in.
			throw new PartialInstallException(current, installedDependencies.Select(m => m.Slug).ToList(), ex);
		}
	}

	public async Task<bool> UninstallAsync(string slug, CancellationToken cancellationToken = default)
	{
		if (_store.GetInstalledMod(slug) is null)
		{
			return false;
		}

		_game?.ThrowIfRunning();

		// Removing it is allowed, because the user may be about to remove the dependents too, but they should know first.
		IReadOnlyList<string> dependents = await FindDependentsAsync(slug, cancellationToken);

		if (dependents.Count > 0)
		{
			DependentRemovalRequest request = new() { ModSlug = slug, Dependents = dependents };

			if (await _prompter.ResolveDependentRemovalAsync(request, cancellationToken) == DependentRemovalChoice.Cancel)
			{
				throw new UninstallCancelledException();
			}
		}

		RemovalState state = new();
		List<string> toDelete = new();

		foreach (InstalledFile file in _store.GetFiles(slug))
		{
			if (await ShouldDeleteAsync(file, state, cancellationToken))
			{
				toDelete.Add(file.Path);
			}
		}

		// The records go first so a failed delete can never leave the database claiming files that no longer exist.
		_store.RemoveMod(slug);

		foreach (string path in toDelete)
		{
			string target = TargetPath(path);
			TryDeleteFile(target);
			PruneEmptyDirectories(target);
		}

		_hooks?.Rebuild();

		return true;
	}

	public async Task<InstalledMod> InstallPackageAsync(
		string slug,
		string? name,
		ThumbnailDto? thumbnail,
		string version,
		FileDto file,
		IReadOnlyList<string> dependencySlugs,
		bool isDependency,
		IProgress<DownloadProgress>? progress = null,
		CancellationToken cancellationToken = default)
	{
		string fileName = Path.GetFileName(file.Name);

		if (string.IsNullOrWhiteSpace(fileName))
		{
			throw new InvalidDataException($"The backend returned an unusable file name '{file.Name}'.");
		}

		// Everything is staged outside the Mods folder first, so a cancelled or failed install never leaves partial files in it.
		string workFolder = Path.Combine(Path.GetTempPath(), "tldw-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(workFolder);

		try
		{
			string downloadPath = Path.Combine(workFolder, "download", fileName);
			await _api.DownloadFileAsync(file, downloadPath, progress, cancellationToken);

			(List<PlannedFile> staged, bool isGodot) = await StageAsync(file, fileName, downloadPath, Path.Combine(workFolder, "staged"), cancellationToken);
			RequireTarget(isGodot);

			InstalledMod record = new()
			{
				Slug = slug,
				Name = name,
				Thumbnail = thumbnail,
				Version = version,
				PackageType = file.PackageType,
				InstalledAt = DateTimeOffset.UtcNow,
				IsDependency = isDependency,
				Target = _targets?.Current,
			};

			await CommitAsync(record, staged, dependencySlugs, workFolder, progress, cancellationToken);

			return record;
		}
		finally
		{
			TryDeleteFolder(workFolder);
		}
	}

	private async Task CommitAsync(
		InstalledMod record,
		List<PlannedFile> staged,
		IReadOnlyList<string> dependencySlugs,
		string workFolder,
		IProgress<DownloadProgress>? progress,
		CancellationToken cancellationToken)
	{
		if (_hooks is not null)
		{
			foreach (PlannedFile file in staged)
			{
				await _hooks.PrepareAsync(file.StagedPath, progress, cancellationToken);
			}
		}

		// All file questions are asked here, before the first write, so Cancel always leaves the Mods folder untouched.
		InstallPlan plan = await PlanAsync(record.Slug, staged, cancellationToken);

		Apply(plan, record, dependencySlugs, Path.Combine(workFolder, "backup"));
		RemoveReplacedMods(record.Slug, plan.Tracked.Select(f => f.RelativePath));

		foreach (string path in plan.ToDelete)
		{
			string target = TargetPath(path);
			TryDeleteFile(target);
			PruneEmptyDirectories(target);
		}

		_hooks?.Rebuild();
	}

	// A local mod and the workshop's copy of it are the same files under two records. When one takes over every file of the other, the old record goes.
	private void RemoveReplacedMods(string slug, IEnumerable<string> newPaths)
	{
		HashSet<string> paths = new(newPaths, StringComparer.OrdinalIgnoreCase);

		foreach (InstalledMod other in GetInstalledMods())
		{
			if (string.Equals(other.Slug, slug, StringComparison.OrdinalIgnoreCase) || !(LocalPackage.IsLocal(slug) || LocalPackage.IsLocal(other.Slug)))
			{
				continue;
			}

			if (_store.GetFiles(other.Slug).All(file => paths.Contains(file.Path)))
			{
				_store.RemoveMod(other.Slug);
			}
		}
	}

	// The loader's own packages are not checked, because they are asked for by game version.
	private void RequireTarget(bool isGodot)
	{
		if (_targets is null || isGodot == (_targets.Current == GameTargets.Godot))
		{
			return;
		}

		throw new WrongGameVersionException(isGodot
			? "This mod is for the Godot version of the game, and you have the Unity version installed."
			: "This mod is for the Unity version of the game, and you have the Godot version installed.");
	}

	private static async Task<(List<PlannedFile> Files, bool IsGodot)> StageAsync(
		FileDto file,
		string fileName,
		string downloadPath,
		string stagingFolder,
		CancellationToken cancellationToken)
	{
		List<PlannedFile> planned = new();

		if (file.PackageType == PackageType.Dll)
		{
			planned.Add(new PlannedFile(fileName, downloadPath, file.Sha256.ToLowerInvariant()));
			return (planned, false);
		}

		Directory.CreateDirectory(stagingFolder);

		string root = Path.GetFullPath(stagingFolder) + Path.DirectorySeparatorChar;
		HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);

		using ZipArchive archive = ZipFile.OpenRead(downloadPath);

		if (GodotPackage.Is(archive.Entries.Select(entry => entry.FullName)))
		{
			planned.Add(new PlannedFile(fileName, downloadPath, file.Sha256.ToLowerInvariant()));
			return (planned, true);
		}

		foreach (ZipArchiveEntry entry in archive.Entries)
		{
			cancellationToken.ThrowIfCancellationRequested();

			// Directory entries have no name, and the directories get created when the files inside them are placed.
			if (string.IsNullOrEmpty(entry.Name))
			{
				continue;
			}

			string stagedPath = Path.GetFullPath(Path.Combine(stagingFolder, entry.FullName));

			// Rejects entries such as ../../x that would otherwise be written outside the extraction folder (zip-slip).
			if (!stagedPath.StartsWith(root, StringComparison.Ordinal))
			{
				throw new InvalidDataException($"Archive entry '{entry.FullName}' points outside the extraction folder.");
			}

			string relativePath = Path.GetRelativePath(stagingFolder, stagedPath).Replace('\\', '/');

			if (!seen.Add(relativePath))
			{
				throw new InvalidDataException($"Archive contains '{relativePath}' more than once.");
			}

			Directory.CreateDirectory(Path.GetDirectoryName(stagedPath)!);
			entry.ExtractToFile(stagedPath, overwrite: false);

			planned.Add(new PlannedFile(relativePath, stagedPath, await FileHasher.Sha256Async(stagedPath, cancellationToken)));
		}

		if (planned.Count == 0)
		{
			throw new InvalidDataException("The archive contains no files.");
		}

		return (planned, false);
	}

	private Task<InstalledMod> InstallVersionAsync(
		ModDetailsDto details,
		VersionDto versionInfo,
		bool isDependency,
		IProgress<DownloadProgress>? progress,
		CancellationToken cancellationToken)
	{
		return InstallPackageAsync(
			details.Slug,
			details.Name,
			details.Thumbnail,
			versionInfo.Version,
			versionInfo.File,
			details.Dependencies.Select(d => d.Slug).ToList(),
			isDependency,
			progress,
			cancellationToken);
	}

	private async Task<List<ModDetailsDto>> ResolveMissingDependenciesAsync(ModDetailsDto root, CancellationToken cancellationToken)
	{
		// Dependencies are added after their own dependencies, so installing in list order always satisfies what each mod needs.
		List<ModDetailsDto> ordered = new();

		// Seeding with the root and tracking everything seen is what stops circular dependencies from looping forever.
		HashSet<string> visited = new(StringComparer.OrdinalIgnoreCase) { root.Slug };

		// Only looked up once a dependency turns out to be missing.
		HashSet<string>? localCopies = null;

		await VisitAsync(root);

		return ordered;

		async Task VisitAsync(ModDetailsDto mod)
		{
			foreach (DependencyDto dependency in mod.Dependencies)
			{
				if (!visited.Add(dependency.Slug))
				{
					continue;
				}

				// An installed dependency is assumed to be satisfied, and its own dependencies were handled when it was installed.
				if (_store.GetInstalledMod(dependency.Slug) is not null)
				{
					continue;
				}

				// So is one the user has their own copy of, such as a mod author's build, which installing would overwrite.
				localCopies ??= new HashSet<string>(
					(await MatchLocalModsAsync(cancellationToken)).Values.Select(match => match.Slug),
					StringComparer.OrdinalIgnoreCase);

				if (localCopies.Contains(dependency.Slug))
				{
					continue;
				}

				ModDetailsDto details = await _api.GetModAsync(dependency.Slug, cancellationToken)
					?? throw new DependencyResolutionException(mod.Slug, dependency.Slug);

				await VisitAsync(details);
				ordered.Add(details);
			}
		}
	}

	// The records only cover mods installed through the workshop, so what local mods need and stand in for is worked out from the workshop mods they look like.
	private async Task<IReadOnlyList<string>> FindDependentsAsync(string slug, CancellationToken cancellationToken)
	{
		HashSet<string> dependents = new(_store.GetDependents(slug), StringComparer.OrdinalIgnoreCase);

		try
		{
			Dictionary<string, ManifestModDto> copies = await MatchLocalModsAsync(cancellationToken);

			// Removing a local copy also takes away the workshop mod it stands in for, unless that is installed as well.
			HashSet<string> removed = new(StringComparer.OrdinalIgnoreCase) { slug };

			if (copies.TryGetValue(slug, out ManifestModDto? own) && _store.GetInstalledMod(own.Slug) is null)
			{
				removed.Add(own.Slug);
				dependents.UnionWith(_store.GetDependents(own.Slug));
			}

			dependents.UnionWith(copies.Where(copy => copy.Value.Dependencies.Any(removed.Contains)).Select(copy => copy.Key));
		}
		catch (Exception ex) when (ex is HttpRequestException or WorkshopApiException)
		{
			// Being offline must not stop an uninstall, and only part of this warning is lost.
		}

		dependents.Remove(slug);

		return dependents.Order(StringComparer.OrdinalIgnoreCase).ToList();
	}

	// The workshop mod each local mod looks like, by the local mod's slug, matched the same way the Installed screen does.
	private async Task<Dictionary<string, ManifestModDto>> MatchLocalModsAsync(CancellationToken cancellationToken)
	{
		Dictionary<string, ManifestModDto> matches = new(StringComparer.OrdinalIgnoreCase);

		List<(string Slug, List<string> Files)> local = _store.GetInstalledMods()
			.Where(mod => LocalPackage.IsLocal(mod.Slug))
			.Select(mod => (mod.Slug, LocalPackage.LoadedFiles(_store, mod.Slug, _modsFolder)))
			.ToList();

		// The workshop is not asked when there is nothing to match.
		if (local.All(mod => mod.Files.Count == 0))
		{
			return matches;
		}

		ManifestDto manifest = await _api.GetManifestAsync(cancellationToken: cancellationToken);
		ModsFolderScanner scanner = new(_store, () => _targets?.Current == GameTargets.Godot);

		foreach ((string slug, List<string> files) in local)
		{
			IReadOnlyList<DetectedMod> described = await scanner.DescribeAsync(_modsFolder, files, manifest.Mods, cancellationToken);

			if (described.Select(file => file.Listing).FirstOrDefault(listing => listing is not null) is ManifestModDto match)
			{
				matches[slug] = match;
			}
		}

		return matches;
	}

	private async Task<VersionDto> ResolveVersionAsync(ModDetailsDto details, string? version, CancellationToken cancellationToken)
	{
		if (version is null)
		{
			return details.Version;
		}

		ModVersionsDto? versions = await _api.GetModVersionsAsync(details.Slug, cancellationToken: cancellationToken);
		VersionDto? match = versions?.Versions.FirstOrDefault(v => string.Equals(v.Version, version, StringComparison.OrdinalIgnoreCase));

		return match ?? throw new ModNotFoundException(details.Slug, version);
	}

	private async Task<InstallPlan> PlanAsync(string slug, List<PlannedFile> staged, CancellationToken cancellationToken)
	{
		InstallPlan plan = new();
		bool overwriteAll = false;

		foreach (PlannedFile file in staged)
		{
			string target = TargetPath(file.RelativePath);

			plan.Tracked.Add(file);

			if (!File.Exists(target))
			{
				plan.ToWrite.Add(file);
				continue;
			}

			string existingHash = await FileHasher.Sha256Async(target, cancellationToken);

			// Already identical on disk, so nothing is written and the client simply takes ownership of it.
			if (existingHash == file.Sha256)
			{
				continue;
			}

			InstallConflict? conflict = Classify(slug, file.RelativePath, existingHash);

			if (conflict is not null && !overwriteAll)
			{
				InstallConflictAnswer answer = await _prompter.ResolveInstallConflictAsync(conflict, cancellationToken);

				if (answer.Choice == InstallConflictChoice.Cancel)
				{
					throw new InstallCancelledException();
				}

				overwriteAll = answer.ApplyToAll;
			}

			plan.ToWrite.Add(file);
		}

		// On an update, files the previous version owned that the new version no longer ships are removed.
		HashSet<string> newPaths = new(plan.Tracked.Select(f => f.RelativePath), StringComparer.OrdinalIgnoreCase);
		RemovalState state = new();

		foreach (InstalledFile old in _store.GetFiles(slug))
		{
			if (!newPaths.Contains(old.Path) && await ShouldDeleteAsync(old, state, cancellationToken))
			{
				plan.ToDelete.Add(old.Path);
			}
		}

		return plan;
	}

	private InstallConflict? Classify(string slug, string relativePath, string existingHash)
	{
		IReadOnlyList<InstalledFile> owners = _store.GetOwners(relativePath);

		if (owners.Count == 0)
		{
			return new InstallConflict { RelativePath = relativePath, Kind = InstallConflictKind.Untracked };
		}

		List<string> others = owners
			.Where(o => !string.Equals(o.ModSlug, slug, StringComparison.OrdinalIgnoreCase))
			.Select(o => o.ModSlug)
			.ToList();

		if (others.Count > 0)
		{
			return new InstallConflict { RelativePath = relativePath, Kind = InstallConflictKind.OwnedByOtherMod, OtherOwners = others };
		}

		// Only this mod owns it, so overwriting is fine unless the user has edited it.
		InstalledFile own = owners[0];

		return own.Sha256 == existingHash
			? null
			: new InstallConflict { RelativePath = relativePath, Kind = InstallConflictKind.ModifiedSinceInstall };
	}

	private async Task<bool> ShouldDeleteAsync(InstalledFile file, RemovalState state, CancellationToken cancellationToken)
	{
		// Another mod still owns it, so only this mod's claim goes away.
		bool sharedWithOthers = _store.GetOwners(file.Path)
			.Any(o => !string.Equals(o.ModSlug, file.ModSlug, StringComparison.OrdinalIgnoreCase));

		string target = TargetPath(file.Path);

		if (sharedWithOthers || !File.Exists(target))
		{
			return false;
		}

		string currentHash = await FileHasher.Sha256Async(target, cancellationToken);

		if (currentHash == file.Sha256)
		{
			return true;
		}

		// The file has been edited since install, so the user decides.
		if (state.DeleteAll)
		{
			return true;
		}

		if (state.KeepAll)
		{
			return false;
		}

		RemovalConflictAnswer answer = await _prompter.ResolveRemovalConflictAsync(
			new RemovalConflict { RelativePath = file.Path, ModSlug = file.ModSlug },
			cancellationToken);

		if (answer.ApplyToAll)
		{
			state.DeleteAll = answer.Choice == RemovalConflictChoice.Delete;
			state.KeepAll = answer.Choice == RemovalConflictChoice.Keep;
		}

		return answer.Choice == RemovalConflictChoice.Delete;
	}

	private void Apply(InstallPlan plan, InstalledMod record, IReadOnlyList<string> dependencySlugs, string backupFolder)
	{
		List<string> written = new();
		List<(string Target, string Backup)> backups = new();

		try
		{
			foreach (PlannedFile file in plan.ToWrite)
			{
				string target = TargetPath(file.RelativePath);
				Directory.CreateDirectory(Path.GetDirectoryName(target)!);

				// Overwritten files are moved aside rather than replaced so a failure part way through can put them back.
				if (File.Exists(target))
				{
					string backup = Path.Combine(backupFolder, file.RelativePath);
					Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
					File.Move(target, backup);
					backups.Add((target, backup));
				}

				File.Copy(file.StagedPath, target);
				written.Add(target);
			}

			List<InstalledFile> files = plan.Tracked
				.Select(f => new InstalledFile { Path = f.RelativePath, ModSlug = record.Slug, Sha256 = f.Sha256 })
				.ToList();

			_store.RecordInstall(record, files, dependencySlugs);
		}
		catch
		{
			Rollback(written, backups);
			throw;
		}
	}

	private static void Rollback(List<string> written, List<(string Target, string Backup)> backups)
	{
		foreach (string target in written)
		{
			TryDeleteFile(target);
		}

		foreach ((string target, string backup) in backups)
		{
			try
			{
				File.Move(backup, target, overwrite: true);
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				// Nothing more can be done, and it must not hide the exception that triggered the rollback.
			}
		}
	}

	private string TargetPath(string relativePath)
	{
		return Path.Combine(_modsFolder, relativePath);
	}

	private void PruneEmptyDirectories(string filePath)
	{
		string? directory = Path.GetDirectoryName(filePath);

		while (directory is not null
			&& directory.Length > _modsFolder.Length
			&& directory.StartsWith(_modsFolder, StringComparison.OrdinalIgnoreCase))
		{
			if (Directory.Exists(directory))
			{
				if (Directory.EnumerateFileSystemEntries(directory).Any())
				{
					return;
				}

				try
				{
					Directory.Delete(directory);
				}
				catch (IOException)
				{
					return;
				}
			}

			directory = Path.GetDirectoryName(directory);
		}
	}

	private static void TryDeleteFile(string path)
	{
		try
		{
			File.Delete(path);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			// A file that is locked, for example by the running game, is left behind rather than failing the whole operation.
		}
	}

	private static void TryDeleteFolder(string path)
	{
		try
		{
			Directory.Delete(path, recursive: true);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			// It is only a temporary folder, so leaving it behind is harmless.
		}
	}

	private sealed record PlannedFile(string RelativePath, string StagedPath, string Sha256);

	private sealed class InstallPlan
	{
		// Files to copy into the Mods folder.
		public List<PlannedFile> ToWrite { get; } = new();

		// Files recorded in the database as owned by the mod, which is every file the package ships.
		public List<PlannedFile> Tracked { get; } = new();

		// Relative paths to delete once the new version is in place.
		public List<string> ToDelete { get; } = new();
	}

	private sealed class RemovalState
	{
		public bool DeleteAll { get; set; }

		public bool KeepAll { get; set; }
	}
}
