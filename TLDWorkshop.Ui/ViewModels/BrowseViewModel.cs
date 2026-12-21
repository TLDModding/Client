using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TLDWorkshop.Core.Api;
using TLDWorkshop.Core.Catalog;
using TLDWorkshop.Core.Discovery;
using TLDWorkshop.Core.Install;
using TLDWorkshop.Core.Models;
using TLDWorkshop.Core.Settings;
using TLDWorkshop.Core.Setup;
using TLDWorkshop.Ui.Services;

namespace TLDWorkshop.Ui.ViewModels;

public sealed partial class BrowseViewModel : ViewModelBase
{
	private readonly IModCatalog _catalog;
	private readonly IWorkshopApiClient _api;
	private readonly Func<IModInstaller> _installer;
	private readonly OperationRunner _operations;
	private readonly IModInventory _inventory;
	private readonly ISettingsService _settings;
	private readonly ThumbnailLoader _thumbnails;
	private readonly ISetupService _setup;
	private readonly IUserPrompter _prompter;
	private readonly ITargetProvider _targets;

	// Held while the choices are replaced, because that clears the dropdown's selection and must not count as the user choosing.
	private bool _settingTargets;

	private IReadOnlyList<ManifestModDto>? _listings;
	private Dictionary<string, BrowseModViewModel> _rows = new(StringComparer.OrdinalIgnoreCase);

	public BrowseViewModel(IModCatalog catalog, IWorkshopApiClient api, Func<IModInstaller> installer, OperationRunner operations, IModInventory inventory, ISettingsService settings, ThumbnailLoader thumbnails, ISetupService setup, IUserPrompter prompter, ITargetProvider targets)
	{
		_targets = targets;
		_catalog = catalog;
		_api = api;
		_installer = installer;
		_operations = operations;
		_inventory = inventory;
		_settings = settings;
		_thumbnails = thumbnails;
		_setup = setup;
		_prompter = prompter;

		IsGrid = settings.Get(SettingDefinitions.PreferredBrowseLayout) == BrowseLayout.Grid;
		SelectedFilter = Filters[0];
		SelectedCategory = Categories[0];
		SelectedSort = Sorts[0];

		_operations.PropertyChanged += (_, e) =>
		{
			if (e.PropertyName != nameof(OperationRunner.IsRunning))
			{
				return;
			}

			RefreshCommand.NotifyCanExecuteChanged();

			foreach (BrowseModViewModel row in _rows.Values)
			{
				row.InstallCommand.NotifyCanExecuteChanged();
			}

			Details?.NotifyCanExecuteChanged();

			// Whatever ran may have installed or removed something, wherever it was started from.
			if (!_operations.IsRunning && _listings is not null && !IsOtherTarget)
			{
				_ = LoadAsync(refreshCatalog: false);
			}
		};
	}

	[ObservableProperty]
	public partial IReadOnlyList<BrowseModViewModel> Mods { get; set; } = Array.Empty<BrowseModViewModel>();

	public IReadOnlyList<BrowseFilter> Filters { get; } =
	[
		new("All mods", BrowseFilterKind.All),
		new("Not installed", BrowseFilterKind.NotInstalled),
		new("Installed", BrowseFilterKind.Installed),
		new("Updates available", BrowseFilterKind.Updates),
	];

	public IReadOnlyList<BrowseSort> Sorts { get; } =
	[
		new("Name (A to Z)", BrowseSortKind.Name),
		new("Recently updated", BrowseSortKind.Updated),
	];

	[ObservableProperty]
	public partial BrowseSort? SelectedSort { get; set; }

	// Every game version the workshop has mods for. The picker is only shown when there is a choice to make.
	[ObservableProperty]
	[NotifyPropertyChangedFor(nameof(HasTargets))]
	public partial IReadOnlyList<TargetChoice> Targets { get; set; } = [];

	public bool HasTargets => Targets.Count > 1;

	[ObservableProperty]
	public partial TargetChoice? SelectedTarget { get; set; }

	// Looking at another game version's mods, which can be read about but not installed.
	[ObservableProperty]
	[NotifyPropertyChangedFor(nameof(OtherTargetText))]
	public partial bool IsOtherTarget { get; set; }

	public string OtherTargetText => $"You are looking at mods for {SelectedTarget?.Name}. Your game is {Targets.FirstOrDefault(choice => choice.Key == _targets.Current)?.Name ?? _targets.Current}, so these cannot be installed.";

	[ObservableProperty]
	public partial IReadOnlyList<CategoryFilter> Categories { get; set; } = [new CategoryFilter("All categories", null)];

	// The search and the dropdowns are kept while the list reloads and while other screens are showing.
	[ObservableProperty]
	public partial string SearchText { get; set; } = string.Empty;

	[ObservableProperty]
	public partial BrowseFilter? SelectedFilter { get; set; }

	[ObservableProperty]
	public partial CategoryFilter? SelectedCategory { get; set; }

	[ObservableProperty]
	[NotifyPropertyChangedFor(nameof(IsList))]
	public partial bool IsGrid { get; set; }

	public bool IsList => !IsGrid;

	[ObservableProperty]
	public partial string Summary { get; set; } = "Loading";

	[ObservableProperty]
	public partial bool CanFilter { get; set; }

	[ObservableProperty]
	public partial bool HasNoMatches { get; set; }

	[ObservableProperty]
	public partial bool IsEmpty { get; set; }

	[ObservableProperty]
	public partial string Notice { get; set; } = string.Empty;

	[ObservableProperty]
	public partial bool HasNotice { get; set; }

	// The mod open in the overlay, if one is.
	[ObservableProperty]
	[NotifyPropertyChangedFor(nameof(IsDetailsOpen))]
	public partial ModDetailsViewModel? Details { get; set; }

	public bool IsDetailsOpen => Details is not null;

	private bool CanStart => !_operations.IsRunning;

	partial void OnSelectedTargetChanged(TargetChoice? value)
	{
		if (_settingTargets || value is null)
		{
			return;
		}

		IsOtherTarget = !string.Equals(value.Key, _targets.Current, StringComparison.Ordinal);
		_ = LoadAsync(refreshCatalog: false);
	}

	partial void OnSearchTextChanged(string value) => ApplyFilter();

	partial void OnSelectedFilterChanged(BrowseFilter? value) => ApplyFilter();

	partial void OnSelectedCategoryChanged(CategoryFilter? value) => ApplyFilter();

	partial void OnSelectedSortChanged(BrowseSort? value) => ApplyFilter();

	public override void OnShown()
	{
		// The command line may have changed the layout since it was last read.
		_settings.Reload();
		IsGrid = _settings.Get(SettingDefinitions.PreferredBrowseLayout) == BrowseLayout.Grid;

		_ = ShowAsync();
	}

	private async Task ShowAsync()
	{
		await LoadTargetsAsync();
		await LoadAsync(refreshCatalog: false);
	}

	// Keeps the choice if it is still there, and otherwise goes back to this game's own version, which is what the game being switched to another branch looks like.
	private async Task LoadTargetsAsync()
	{
		try
		{
			IReadOnlyList<TargetDto> targets = await _api.GetTargetsAsync();
			string? wanted = IsOtherTarget ? SelectedTarget?.Key : _targets.Current;

			_settingTargets = true;

			try
			{
				Targets = targets.Select(target => new TargetChoice(target.Key, target.Name)).ToList();
				SelectedTarget = Targets.FirstOrDefault(choice => choice.Key == wanted) ?? Targets.FirstOrDefault(choice => choice.Key == _targets.Current);
			}
			finally
			{
				_settingTargets = false;
			}

			IsOtherTarget = SelectedTarget is not null && SelectedTarget.Key != _targets.Current;
		}
		catch (Exception ex) when (ex is HttpRequestException or WorkshopApiException or OperationCanceledException)
		{
			// An older workshop has no list, or it could not be reached, and either way there is only the one game version to show.
			Targets = [];
			IsOtherTarget = false;
		}
	}

	[RelayCommand]
	private void ShowList() => SetLayout(BrowseLayout.List);

	[RelayCommand]
	private void ShowGrid() => SetLayout(BrowseLayout.Grid);

	[RelayCommand(CanExecute = nameof(CanStart))]
	private async Task RefreshAsync()
	{
		await LoadAsync(refreshCatalog: true);
	}

	public void CloseDetails()
	{
		Details?.Detach();
		Details = null;
	}

	private void SetLayout(BrowseLayout layout)
	{
		IsGrid = layout == BrowseLayout.Grid;
		_settings.Set(SettingDefinitions.PreferredBrowseLayout, layout);
	}

	private Task OpenAsync(BrowseModViewModel mod)
	{
		CloseDetails();

		// The listing names dependencies by slug only, and their own listings have their names.
		List<string> dependencies = mod.Listing.Dependencies
			.Select(slug => _rows.TryGetValue(slug, out BrowseModViewModel? other) ? other.Name : slug)
			.ToList();

		ModDetailsViewModel details = new(
			mod,
			dependencies,
			_thumbnails,
			(version, versionText) => InstallAsync(mod, version, versionText),
			() => CanStart && !IsOtherTarget,
			CloseDetails,
			() => InstallAsync(mod, null, mod.Listing.Version.Version, returning: true));

		Details = details;

		// Not awaited, because the command would otherwise stay busy and the mod could not be reopened until the versions arrived.
		_ = details.LoadVersionsAsync(_api, IsOtherTarget ? SelectedTarget?.Key : null);

		return Task.CompletedTask;
	}

	// A null version means whatever the main button offers, or the recommended release when returning to it.
	private async Task InstallAsync(BrowseModViewModel mod, string? version, string versionText, bool returning = false)
	{
		// An update keeps a mod that was only installed as a dependency marked as one, and so does returning to the recommended release.
		ModUpdate? available = version is null && !returning ? mod.Update : null;
		bool update = available is not null || returning;
		string? target = available is null ? version : available.Version;
		versionText = available?.VersionText ?? versionText;

		await _operations.RunAsync(
			$"{(update ? "Updating" : "Installing")} {mod.Name}",
			$"{mod.Name} {versionText} installed",
			async (progress, cancellationToken) =>
			{
				// The command line may have changed the automatic re-patch setting since it was last read.
				_settings.Reload();

				await SetupGate.EnsureReadyAsync(_setup, _prompter, mod.Listing.Slug, mod.Name, progress, cancellationToken);

				if (update)
				{
					await _installer().UpdateAsync(mod.Listing.Slug, target, progress, cancellationToken);
				}
				else
				{
					await _installer().InstallAsync(mod.Listing.Slug, target, progress, cancellationToken);
				}
			});
	}

	private void ApplyFilter()
	{
		if (_listings is null)
		{
			return;
		}

		BrowseFilterKind kind = SelectedFilter?.Kind ?? BrowseFilterKind.All;

		IEnumerable<ManifestModDto> ordered = ModSearch.Filter(_listings, SearchText, SelectedCategory?.Category);

		// Sorting by name leaves the search's own order, which is by name until something is typed and then puts the best matches first.
		if (SelectedSort?.Kind == BrowseSortKind.Updated)
		{
			ordered = ordered
				.OrderByDescending(listing => listing.Version.Date)
				.ThenBy(listing => listing.Name, StringComparer.OrdinalIgnoreCase);
		}

		List<BrowseModViewModel> matches = ordered
			.Select(listing => _rows[listing.Slug])
			.Where(row => kind switch
			{
				BrowseFilterKind.NotInstalled => !row.IsInstalled,
				BrowseFilterKind.Installed => row.IsInstalled,
				BrowseFilterKind.Updates => row.UpdateAvailable,
				_ => true,
			})
			.ToList();

		// An unchanged list is left alone, so the screen does not rebuild itself after every operation.
		if (!matches.SequenceEqual(Mods))
		{
			Mods = matches;
		}

		HasNoMatches = _listings.Count > 0 && Mods.Count == 0;
		IsEmpty = _listings.Count == 0;
		CanFilter = _listings.Count > 0;
		Summary = Mods.Count == _listings.Count
			? Count(_listings.Count)
			: $"{Mods.Count} of {Count(_listings.Count)}";

		static string Count(int count) => count == 1 ? "1 mod" : $"{count} mods";
	}

	private void UseListings(IReadOnlyList<ManifestModDto> listings)
	{
		CloseDetails();

		// Read first, because replacing the choices clears the dropdown's selection.
		string? selected = SelectedCategory?.Category;

		_rows = listings.ToDictionary(
			listing => listing.Slug,
			listing => new BrowseModViewModel(listing, _thumbnails, OpenAsync, mod => InstallAsync(mod, null, mod.Listing.Version.Version), () => CanStart && !IsOtherTarget) { ViewOnly = IsOtherTarget },
			StringComparer.OrdinalIgnoreCase);
		_listings = listings;

		Categories = [new CategoryFilter("All categories", null), .. ModSearch.Categories(listings).Select(category => new CategoryFilter(category, category))];
		SelectedCategory = Categories.FirstOrDefault(choice => string.Equals(choice.Category, selected, StringComparison.OrdinalIgnoreCase)) ?? Categories[0];
	}

	// Never throws, because OnShown calls it without anyone to catch.
	private async Task LoadAsync(bool refreshCatalog)
	{
		List<string> notices = new();

		try
		{
			IReadOnlyList<ManifestModDto> listings;

			try
			{
				// Another game version's mods are fetched on their own and never cached, so they cannot be mistaken for what this game can install.
				listings = IsOtherTarget && SelectedTarget is not null
					? (await _api.GetManifestAsync(SelectedTarget.Key)).Mods
					: await _catalog.GetModsAsync(refreshCatalog);
			}
			catch (Exception ex) when (ex is HttpRequestException or WorkshopApiException or OperationCanceledException)
			{
				Notice = "Could not reach the workshop. Press Refresh to try again.";
				HasNotice = true;

				if (_listings is null)
				{
					Summary = "Not loaded";
				}

				return;
			}

			if (!ReferenceEquals(listings, _listings))
			{
				UseListings(listings);
			}

			if (IsOtherTarget)
			{
				// What is installed is for this game, so none of it says anything about these mods.
				ApplyFilter();
				Notice = OtherTargetText;
				HasNotice = true;

				return;
			}

			// Nothing is adopted here, because the Installed screen does that and a mod that is only found counts as installed anyway.
			ModInventoryResult inventory = await Task.Run(() => _inventory.LoadAsync(listings, adopt: false));

			if (inventory.FolderUnreadable)
			{
				notices.Add("Could not read the mods folder, so mods installed some other way are not marked.");
			}

			Dictionary<string, string> installed = inventory.Installed.ToDictionary(mod => mod.Slug, mod => mod.Version, StringComparer.OrdinalIgnoreCase);
			HashSet<string> found = new(inventory.Found.Where(mod => mod.Listing is not null).Select(mod => mod.Listing!.Slug), StringComparer.OrdinalIgnoreCase);

			foreach (BrowseModViewModel row in _rows.Values)
			{
				row.InstalledVersion = installed.GetValueOrDefault(row.Listing.Slug);
				row.IsFound = row.InstalledVersion is null && found.Contains(row.Listing.Slug);
			}
		}
		catch (Exception)
		{
			notices.Add("Could not check which mods are installed.");
		}

		ApplyFilter();
		Notice = string.Join(" ", notices);
		HasNotice = notices.Count > 0;
	}
}
