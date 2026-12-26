using TLDWorkshop.Core.Api;
using TLDWorkshop.Core.Game;
using TLDWorkshop.Core.Models;

namespace TLDWorkshop.Core.Install;

public sealed class LoaderInstaller : ILoaderInstaller
{
	// The game package goes first because the patcher needs the loader dll in place before it can run.
	private static readonly LoaderRoot[] Roots = { LoaderRoot.Game, LoaderRoot.Mods };

	// Removal runs the other way round, so the loader dll in the game folder is the last thing to go.
	private static readonly LoaderRoot[] RemovalOrder = { LoaderRoot.Mods, LoaderRoot.Game };

	private readonly IWorkshopApiClient _api;
	private readonly IInstallStore _store;
	private readonly string _target;
	private readonly Dictionary<LoaderRoot, string> _folders;
	private readonly Dictionary<LoaderRoot, ModInstaller> _installers;

	public LoaderInstaller(IWorkshopApiClient api, IInstallStore store, IUserPrompter prompter, string target, string loaderFolder, string modsFolder)
	{
		_api = api;
		_store = store;
		_target = target;

		_folders = new Dictionary<LoaderRoot, string>
		{
			[LoaderRoot.Game] = Path.TrimEndingDirectorySeparator(Path.GetFullPath(loaderFolder)),
			[LoaderRoot.Mods] = Path.TrimEndingDirectorySeparator(Path.GetFullPath(modsFolder)),
		};

		// Each root gets its own installer because staging, conflict handling and rollback all work relative to a single folder.
		_installers = Roots.ToDictionary(root => root, root => new ModInstaller(api, store, prompter, _folders[root]));
	}

	public int StepCount => Roots.Length;

	public Task<LoaderInstallResult> InstallAsync(
		IProgress<OperationProgress>? progress = null,
		CancellationToken cancellationToken = default)
	{
		return SyncAsync(verifyFiles: false, progress, cancellationToken);
	}

	public Task<LoaderInstallResult> RepairAsync(
		IProgress<OperationProgress>? progress = null,
		CancellationToken cancellationToken = default)
	{
		return SyncAsync(verifyFiles: true, progress, cancellationToken);
	}

	public async Task UninstallAsync(
		IProgress<OperationProgress>? progress = null,
		CancellationToken cancellationToken = default)
	{
		for (int index = 0; index < RemovalOrder.Length; index++)
		{
			LoaderRoot root = RemovalOrder[index];

			StepProgress.Start(progress, $"Removing the loader ({Describe(root)})", index + 1, RemovalOrder.Length);

			// Only the files this package put there are removed, so mods that share the folder are never touched.
			await _installers[root].UninstallAsync(LoaderSlugs.For(root), cancellationToken);
		}
	}

	public async Task<IReadOnlyList<LoaderFileProblem>> VerifyAsync(CancellationToken cancellationToken = default)
	{
		List<LoaderFileProblem> problems = new();

		foreach (LoaderRoot root in Roots)
		{
			problems.AddRange(await FindProblemsAsync(root, cancellationToken));
		}

		return problems;
	}

	public async Task<bool> IsUpdateAvailableAsync(CancellationToken cancellationToken = default)
	{
		foreach (LoaderRoot root in Roots)
		{
			InstalledMod? current = _store.GetInstalledMod(LoaderSlugs.For(root));
			LoaderPackageInfo? info = await _api.GetLoaderPackageInfoAsync(root, cancellationToken);

			// A release that stops shipping a root is a change too, because the next sync would remove what it put there.
			if (info is null)
			{
				if (current is not null)
				{
					return true;
				}

				continue;
			}

			if (current is null || !string.Equals(current.Version, info.Hash, StringComparison.OrdinalIgnoreCase))
			{
				return true;
			}
		}

		return false;
	}

	private string Describe(LoaderRoot root)
	{
		if (root == LoaderRoot.Mods)
		{
			return "mods folder";
		}

		return _target == GameTargets.Godot ? "loader folder" : "game folder";
	}

	private static List<string> ChangedSlugs(List<LoaderRootResult> results)
	{
		return results
			.Where(result => result.Outcome is LoaderRootOutcome.Installed or LoaderRootOutcome.Updated)
			.Select(result => LoaderSlugs.For(result.Root))
			.ToList();
	}

	private async Task<LoaderInstallResult> SyncAsync(bool verifyFiles, IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
	{
		List<LoaderRootResult> results = new();

		for (int index = 0; index < Roots.Length; index++)
		{
			LoaderRoot root = Roots[index];

			try
			{
				StepProgress? step = StepProgress.Start(progress, $"Loader ({Describe(root)})", index + 1, Roots.Length);

				results.Add(await SyncRootAsync(root, verifyFiles, step, cancellationToken));
			}
			catch (Exception ex) when (ChangedSlugs(results).Count > 0)
			{
				// A root that was already brought up to date is valid on its own and stays, so the caller is told what state things are in.
				throw new PartialInstallException(LoaderSlugs.For(root), ChangedSlugs(results), ex);
			}
		}

		return new LoaderInstallResult { Roots = results };
	}

	private async Task<LoaderRootResult> SyncRootAsync(LoaderRoot root, bool verifyFiles, IProgress<DownloadProgress>? progress, CancellationToken cancellationToken)
	{
		string slug = LoaderSlugs.For(root);
		InstalledMod? current = _store.GetInstalledMod(slug);
		LoaderPackageInfo? info = await _api.GetLoaderPackageInfoAsync(root, cancellationToken);

		if (info is null)
		{
			if (current is null)
			{
				return new LoaderRootResult { Root = root, Outcome = LoaderRootOutcome.NotShipped };
			}

			// The active release no longer ships anything for this root, so what an earlier release put there goes like any file a new version stops shipping.
			await _installers[root].UninstallAsync(slug, cancellationToken);

			return new LoaderRootResult { Root = root, Outcome = LoaderRootOutcome.Removed };
		}

		// A matching hash is not enough on its own, because a deleted loader file would otherwise never be put back.
		// A repair also compares the files themselves, so one that was edited or corrupted is replaced as well.
		if (current is not null
			&& string.Equals(current.Version, info.Hash, StringComparison.OrdinalIgnoreCase)
			&& (verifyFiles ? (await FindProblemsAsync(root, cancellationToken)).Count == 0 : FilesPresent(root, slug)))
		{
			return new LoaderRootResult { Root = root, Outcome = LoaderRootOutcome.UpToDate, Hash = info.Hash };
		}

		// The package is described as an ordinary file so the existing download, size check and hash check apply to it unchanged.
		FileDto file = new()
		{
			Url = info.Url,
			Name = "loader-" + root.ToString().ToLowerInvariant() + ".zip",
			PackageType = PackageType.Zip,
			Size = info.Size,
			Sha256 = info.Hash,
		};

		await _installers[root].InstallPackageAsync(slug, name: null, thumbnail: null, info.Hash, file, Array.Empty<string>(), isDependency: false, progress, cancellationToken);

		return new LoaderRootResult
		{
			Root = root,
			Outcome = current is null ? LoaderRootOutcome.Installed : LoaderRootOutcome.Updated,
			Hash = info.Hash,
		};
	}

	private bool FilesPresent(LoaderRoot root, string slug)
	{
		return _store.GetFiles(slug).All(file => File.Exists(Path.Combine(_folders[root], file.Path)));
	}

	private async Task<List<LoaderFileProblem>> FindProblemsAsync(LoaderRoot root, CancellationToken cancellationToken)
	{
		List<LoaderFileProblem> problems = new();

		foreach (InstalledFile file in _store.GetFiles(LoaderSlugs.For(root)))
		{
			string path = Path.Combine(_folders[root], file.Path);

			if (!File.Exists(path))
			{
				problems.Add(new LoaderFileProblem { Root = root, Path = file.Path, Kind = LoaderFileProblemKind.Missing });
				continue;
			}

			try
			{
				string hash = await FileHasher.Sha256Async(path, cancellationToken);

				if (!string.Equals(hash, file.Sha256, StringComparison.OrdinalIgnoreCase))
				{
					problems.Add(new LoaderFileProblem { Root = root, Path = file.Path, Kind = LoaderFileProblemKind.Modified });
				}
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				// A file the running game has locked cannot be read, and guessing that it is damaged would send the user into a pointless repair.
			}
		}

		return problems;
	}
}
