using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TLDWorkshop.Core.Api;
using TLDWorkshop.Core.Catalog;
using TLDWorkshop.Core.Diagnostics;
using TLDWorkshop.Core.Discovery;
using TLDWorkshop.Core.Game;
using TLDWorkshop.Core.Install;
using TLDWorkshop.Core.Models;
using TLDWorkshop.Core.Settings;
using TLDWorkshop.Core.Setup;
using TLDWorkshop.Ui.Dialogs;
using TLDWorkshop.Ui.Services;

namespace TLDWorkshop.Ui.ViewModels;

public sealed partial class InstalledViewModel : ViewModelBase
{
	private readonly IModCatalog _catalog;
	private readonly Func<IModInstaller> _installer;
	private readonly OperationRunner _operations;
	private readonly DialogHostViewModel _dialogs;
	private readonly ModsFolderLocator _modsFolder;
	private readonly IModInventory _inventory;
	private readonly ThumbnailLoader _thumbnails;
	private readonly ISetupService _setup;
	private readonly IUserPrompter _prompter;
	private readonly ISettingsService _settings;
	private readonly ITargetProvider _targets;

	// Everything that was loaded. Mods is the part of it that passes the filter.
	private IReadOnlyList<InstalledModViewModel> _allMods = Array.Empty<InstalledModViewModel>();

	// The installer needs the game to be found, so it is only asked for when an action needs it, and the list itself never does.
	public InstalledViewModel(IModCatalog catalog, Func<IModInstaller> installer, OperationRunner operations, DialogHostViewModel dialogs, ModsFolderLocator modsFolder, IModInventory inventory, ThumbnailLoader thumbnails, ISetupService setup, IUserPrompter prompter, ISettingsService settings, ITargetProvider targets)
	{
		_targets = targets;
		_catalog = catalog;
		_installer = installer;
		_operations = operations;
		_dialogs = dialogs;
		_modsFolder = modsFolder;
		_inventory = inventory;
		_thumbnails = thumbnails;
		_setup = setup;
		_prompter = prompter;
		_settings = settings;
		SelectedFilter = Filters[0];

		// The buttons are disabled while an operation runs, and every command has to be told when that changes.
		_operations.PropertyChanged += (_, e) =>
		{
			if (e.PropertyName != nameof(OperationRunner.IsRunning))
			{
				return;
			}

			RefreshCommand.NotifyCanExecuteChanged();
			UpdateAllCommand.NotifyCanExecuteChanged();

			foreach (InstalledModViewModel mod in _allMods)
			{
				mod.NotifyCanExecuteChanged();
			}
		};
	}

	[ObservableProperty]
	public partial IReadOnlyList<InstalledModViewModel> Mods { get; set; } = Array.Empty<InstalledModViewModel>();

	public IReadOnlyList<InstalledFilter> Filters { get; } =
	[
		new("All mods", InstalledFilterKind.All),
		new("Updates available", InstalledFilterKind.Updates),
		new("Dependencies", InstalledFilterKind.Dependencies),
		new("Local files", InstalledFilterKind.Local),
		new("Differs from workshop", InstalledFilterKind.Differs),
		new("Not in the workshop", InstalledFilterKind.NotInWorkshop),
	];

	// Both are kept while the list reloads and while other screens are showing.
	[ObservableProperty]
	public partial string SearchText { get; set; } = string.Empty;

	[ObservableProperty]
	public partial InstalledFilter? SelectedFilter { get; set; }

	// There is nothing to filter until something has loaded.
	[ObservableProperty]
	public partial bool CanFilter { get; set; }

	[ObservableProperty]
	public partial bool HasNoMatches { get; set; }

	[ObservableProperty]
	public partial string Summary { get; set; } = "Loading";

	[ObservableProperty]
	public partial bool IsEmpty { get; set; }

	[ObservableProperty]
	public partial string Notice { get; set; } = string.Empty;

	[ObservableProperty]
	public partial bool HasNotice { get; set; }

	[ObservableProperty]
	[NotifyPropertyChangedFor(nameof(HasUpdates))]
	[NotifyPropertyChangedFor(nameof(UpdateAllText))]
	public partial int UpdateCount { get; set; }

	public bool HasUpdates => UpdateCount > 0;

	public string UpdateAllText => $"Update all ({UpdateCount})";

	private bool CanStart => !_operations.IsRunning;

	partial void OnSearchTextChanged(string value) => ApplyFilter();

	partial void OnSelectedFilterChanged(InstalledFilter? value) => ApplyFilter();

	private void ApplyFilter()
	{
		InstalledFilterKind kind = SelectedFilter?.Kind ?? InstalledFilterKind.All;
		string[] terms = (SearchText ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

		// Every word has to match something, as in the workshop search.
		bool Matches(string text) => terms.All(term => text.Contains(term, StringComparison.CurrentCultureIgnoreCase));

		Mods = _allMods
			.Where(mod => kind switch
			{
				InstalledFilterKind.Updates => mod.UpdateAvailable,
				InstalledFilterKind.Dependencies => mod.IsDependency,
				InstalledFilterKind.Local => mod.IsLocal,
				InstalledFilterKind.Differs => mod.DiffersFromWorkshop,
				InstalledFilterKind.NotInWorkshop => mod.NotInWorkshop,
				_ => true,
			} && Matches(mod.SearchableText))
			.ToList();

		CanFilter = _allMods.Count > 0;
		HasNoMatches = CanFilter && Mods.Count == 0;
	}

	public override void OnShown()
	{
		// Another screen may have installed something since the list was last built.
		_ = LoadAsync(refreshCatalog: false);
	}

	// Awaited at start-up, because a link must not be installed while existing mods are still being taken over.
	public Task LoadAtStartupAsync() => LoadAsync(refreshCatalog: false);

	[RelayCommand(CanExecute = nameof(CanStart))]
	private async Task RefreshAsync()
	{
		await LoadAsync(refreshCatalog: true);
	}

	// Only looks at the folder, so it stays available while an operation runs.
	[RelayCommand]
	private async Task OpenModsFolderAsync()
	{
		try
		{
			await Task.Run(() =>
			{
				string folder = _modsFolder.Locate()
					?? throw new SetupBlockedException(SetupState.GameNotFound, "Could not find The Long Drive in any Steam library, and its mods folder cannot be worked out without it.");

				// Nothing may have been installed yet, and an empty folder is more useful than an error.
				Directory.CreateDirectory(folder);

				using Process? process = Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
			});
		}
		catch (Exception ex)
		{
			DialogRequest request = new()
			{
				Title = "Could not open the mods folder",
				Message = FailureClassifier.Classify(ex).Message,
				Buttons = [new DialogButtonSpec("Close", DialogButtonKind.Primary)],
				CancelIndex = 0,
			};

			await _dialogs.ShowAsync(request, CancellationToken.None);
		}
	}

	private async Task ReturnToRecommendedAsync(InstalledModViewModel mod)
	{
		await _operations.RunAsync(
			$"Returning {mod.Name} to the recommended release",
			$"{mod.Name} returned to the recommended release",
			(progress, cancellationToken) => _installer().UpdateAsync(mod.Slug, null, progress, cancellationToken));

		await LoadAsync(refreshCatalog: false);
	}

	private async Task InstallWorkshopVersionAsync(InstalledModViewModel mod)
	{
		ManifestModDto listing = mod.Match!;

		DialogRequest request = new()
		{
			Title = $"Install the workshop version of {mod.Name}?",
			Message = $"This installs version {listing.Version.Version} from the workshop over the copy in your Mods folder. You will be asked before any file that differs is overwritten.",
			Buttons = [new DialogButtonSpec("Install", DialogButtonKind.Primary), new DialogButtonSpec("Cancel")],
			CancelIndex = 1,
		};

		DialogOutcome outcome = await _dialogs.ShowAsync(request, CancellationToken.None);

		if (outcome.ButtonIndex != 0)
		{
			return;
		}

		// The files belong to the local mod, so Core asks about each one that differs, through the same dialogs as every other question.
		await _operations.RunAsync(
			$"Installing {mod.Name}",
			$"{mod.Name} installed",
			async (progress, cancellationToken) =>
			{
				// The command line may have changed the automatic re-patch setting since it was last read.
				_settings.Reload();

				await SetupGate.EnsureReadyAsync(_setup, _prompter, listing.Slug, mod.Name, progress, cancellationToken);
				await _installer().InstallAsync(listing.Slug, null, progress, cancellationToken);
			});

		await LoadAsync(refreshCatalog: false);
	}

	// Files dropped onto the window. Each one is handled on its own, so one that cannot be installed does not stop the rest.
	public async Task InstallFilesAsync(IReadOnlyList<string> paths)
	{
		IReadOnlyList<ManifestModDto>? workshop = null;

		try
		{
			workshop = await _catalog.GetModsAsync();
		}
		catch (Exception ex) when (ex is HttpRequestException or WorkshopApiException or OperationCanceledException)
		{
			// Offline, so nothing can be recognised and every file is treated as a local one.
		}

		foreach (string path in paths)
		{
			await InstallFileAsync(path, workshop);
		}

		await LoadAsync(refreshCatalog: false);
	}

	private async Task InstallFileAsync(string path, IReadOnlyList<ManifestModDto>? workshop)
	{
		LocalPackage package;

		try
		{
			package = await Task.Run(() => LocalPackage.ReadAsync(path, workshop));

			// Said now, so the user is not asked to set the game up for a mod that cannot go in it.
			bool godotInstalled = _targets.Current == GameTargets.Godot;

			if (package.Listing is null && package.IsGodot != godotInstalled)
			{
				throw new WrongGameVersionException($"This mod is for the {(godotInstalled ? "Unity" : "Godot")} version of the game, and you have the {(godotInstalled ? "Godot" : "Unity")} version installed.");
			}
		}
		catch (Exception ex)
		{
			DialogRequest failure = new()
			{
				Title = $"Could not install {Path.GetFileName(path)}",
				Message = FailureClassifier.Classify(ex).Message,
				Buttons = [new DialogButtonSpec("Close", DialogButtonKind.Primary)],
				CancelIndex = 0,
			};

			await _dialogs.ShowAsync(failure, CancellationToken.None);

			return;
		}

		ManifestModDto? listing = package.Listing;
		string name = listing?.Name ?? package.Name;

		DialogRequest request = new()
		{
			Title = $"Install {name}?",
			Message = listing is not null
				? $"This file is version {listing.Version.Version} of {name} from the workshop."
				: $"{Path.GetFileName(path)} does not match anything in the workshop. Mods can run any code on your computer, so only install files from people you trust.",
			Buttons = [new DialogButtonSpec("Install", DialogButtonKind.Primary), new DialogButtonSpec("Cancel")],
			CancelIndex = 1,
		};

		DialogOutcome outcome = await _dialogs.ShowAsync(request, CancellationToken.None);

		if (outcome.ButtonIndex != 0)
		{
			return;
		}

		await _operations.RunAsync(
			$"Installing {name}",
			$"{name} installed",
			async (progress, cancellationToken) =>
			{
				// The command line may have changed the automatic re-patch setting since it was last read.
				_settings.Reload();

				await SetupGate.EnsureReadyAsync(_setup, _prompter, listing?.Slug ?? package.Slug, name, progress, cancellationToken);

				if (listing is null)
				{
					await _installer().InstallLocalAsync(package, cancellationToken);
				}
				else
				{
					// Installed from the workshop, so its dependencies and updates work as they do for any other mod.
					await _installer().InstallAsync(listing.Slug, listing.Version.Version, progress, cancellationToken);
				}
			});
	}

	[RelayCommand(CanExecute = nameof(CanStart))]
	private async Task UpdateAllAsync()
	{
		List<InstalledModViewModel> targets = _allMods.Where(mod => mod.UpdateAvailable).ToList();

		if (targets.Count == 0)
		{
			return;
		}

		// One operation for the whole batch, so the queue and the status bar treat it as a single piece of work. It stops at the first mod that fails or is cancelled, and mods already updated stay updated.
		await _operations.RunAsync(
			$"Updating {targets.Count} mods",
			$"{targets.Count} mods updated",
			async (progress, cancellationToken) =>
			{
				IModInstaller installer = _installer();

				for (int index = 0; index < targets.Count; index++)
				{
					await installer.UpdateAsync(targets[index].Slug, targets[index].UpdateVersion, new BatchProgress(progress, index + 1, targets.Count), cancellationToken);
				}
			});

		await LoadAsync(refreshCatalog: false);
	}

	private async Task UpdateAsync(InstalledModViewModel mod)
	{
		await _operations.RunAsync(
			$"Updating {mod.Name}",
			$"{mod.Name} updated",
			(progress, cancellationToken) => _installer().UpdateAsync(mod.Slug, mod.UpdateVersion, progress, cancellationToken));

		await LoadAsync(refreshCatalog: false);
	}

	private async Task UninstallAsync(InstalledModViewModel mod)
	{
		DialogRequest request = new()
		{
			Title = $"Uninstall {mod.Name}?",
			// A local dll may have been copied in by hand along with folders nothing here knows about.
			Message = mod.IsLocal && mod.PackageType == PackageType.Dll
				? "Only its .dll file will be deleted. Any other files or folders that came with it are left in your Mods folder."
				: "The files it installed will be deleted. Files it created later, such as its settings, are left in place.",
			Buttons = [new DialogButtonSpec("Uninstall", DialogButtonKind.Danger), new DialogButtonSpec("Cancel", DialogButtonKind.Primary)],
			CancelIndex = 1,
		};

		DialogOutcome outcome = await _dialogs.ShowAsync(request, CancellationToken.None);

		if (outcome.ButtonIndex != 0)
		{
			return;
		}

		// Dependents and edited files are asked about by Core while this runs, through the same dialogs as every other question.
		await _operations.RunAsync(
			$"Uninstalling {mod.Name}",
			$"{mod.Name} uninstalled",
			(progress, cancellationToken) => _installer().UninstallAsync(mod.Slug, cancellationToken));

		await LoadAsync(refreshCatalog: false);
	}

	private static string Describe(int installed)
	{
		return installed switch
		{
			0 => "Nothing installed yet",
			1 => "1 mod installed",
			_ => $"{installed} mods installed",
		};
	}

	// Never throws, because OnShown calls it without anyone to catch.
	private async Task LoadAsync(bool refreshCatalog)
	{
		IReadOnlyList<ManifestModDto>? listings = null;
		Dictionary<string, ManifestModDto>? workshop = null;
		List<string> notices = new();

		try
		{
			listings = await _catalog.GetModsAsync(refreshCatalog);
			workshop = listings.ToDictionary(listing => listing.Slug, StringComparer.OrdinalIgnoreCase);
		}
		catch (Exception ex) when (ex is HttpRequestException or WorkshopApiException or OperationCanceledException)
		{
			// Being offline is ordinary, and only the authors, the update check and any picture not yet downloaded are lost, so the list is still shown.
			notices.Add("Could not reach the workshop, unable to check for updates.");
		}

		ModInventoryResult inventory;

		try
		{
			// A running operation may be part way through writing files, so nothing is adopted until the load that follows it.
			bool adopt = !_operations.IsRunning;

			inventory = await Task.Run(() => _inventory.LoadAsync(listings, adopt));
		}
		catch (Exception ex)
		{
			_allMods = Array.Empty<InstalledModViewModel>();
			ApplyFilter();
			UpdateCount = 0;
			IsEmpty = false;
			Summary = "Could not read the installed mods";
			Notice = FailureClassifier.Classify(ex).Message;
			HasNotice = true;

			return;
		}

		if (inventory.FolderUnreadable)
		{
			notices.Add("Could not read the mods folder, so mods added to it some other way may be missing.");
		}

		int otherTarget = inventory.Installed.Count(mod => !mod.IsFor(_targets.Current));

		if (otherTarget > 0)
		{
			notices.Add(otherTarget == 1
				? "1 installed mod was installed for a different game version than the one you have now, so it may not work and will not be offered updates."
				: $"{otherTarget} installed mods were installed for a different game version than the one you have now, so they may not work and will not be offered updates.");
		}

		IReadOnlyList<InstalledMod> installed = inventory.Installed;
		HashSet<string> managedSlugs = new(installed.Select(mod => mod.Slug), StringComparer.OrdinalIgnoreCase);

		// What the installed mods need, going by the workshop's listing of each one or of the mod a local one looks like.
		// The saved flag is not enough, because it is never set for a mod that was already in the folder.
		HashSet<string> needed = new(
			installed.SelectMany(mod => (inventory.Local.GetValueOrDefault(mod.Slug)?.Listing ?? workshop?.GetValueOrDefault(mod.Slug))?.Dependencies ?? []),
			StringComparer.OrdinalIgnoreCase);

		string target = _targets.Current;

		List<InstalledModViewModel> rows = installed
			.Select(mod =>
			{
				ManifestModDto? listing = null;
				workshop?.TryGetValue(mod.Slug, out listing);

				inventory.Local.TryGetValue(mod.Slug, out DetectedMod? local);
				bool alreadyManaged = managedSlugs.Contains(local?.Listing?.Slug ?? string.Empty);

				return new InstalledModViewModel(mod, listing, workshop is not null, _thumbnails, UpdateAsync, UninstallAsync, () => CanStart, local, alreadyManaged, InstallWorkshopVersionAsync, needed.Contains(local?.Listing?.Slug ?? mod.Slug), ReturnToRecommendedAsync, mod.IsFor(target) ? null : mod.Target);
			})
			.OrderBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase)
			.ToList();

		_allMods = rows;
		ApplyFilter();
		UpdateCount = rows.Count(row => row.UpdateAvailable);
		IsEmpty = rows.Count == 0;
		Notice = string.Join(" ", notices);
		HasNotice = notices.Count > 0;

		Summary = Describe(rows.Count);
	}
}
