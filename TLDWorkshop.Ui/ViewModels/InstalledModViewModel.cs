using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TLDWorkshop.Core.Discovery;
using TLDWorkshop.Core.Install;
using TLDWorkshop.Core.Models;
using TLDWorkshop.Ui.Services;

namespace TLDWorkshop.Ui.ViewModels;

// One row of the Installed screen. A row is rebuilt whenever the list reloads, so only the picture, which arrives late, changes after it is created.
public sealed partial class InstalledModViewModel : ObservableObject
{
	public InstalledModViewModel(
		InstalledMod mod,
		ManifestModDto? listing,
		bool workshopKnown,
		ThumbnailLoader thumbnails,
		Func<InstalledModViewModel, Task> update,
		Func<InstalledModViewModel, Task> uninstall,
		Func<bool> canStart,
		DetectedMod? local = null,
		bool alreadyManaged = false,
		Func<InstalledModViewModel, Task>? installWorkshopVersion = null,
		bool isNeeded = false,
		Func<InstalledModViewModel, Task>? returnToRecommended = null,
		string? otherTarget = null)
	{
		// What the workshop lists is for this game's version, so it says nothing about a mod installed for another one.
		OtherTarget = otherTarget;

		if (otherTarget is not null)
		{
			listing = null;
		}

		Slug = mod.Slug;
		Version = mod.Version;
		IsDependency = mod.IsDependency || isNeeded;

		IsLocal = LocalPackage.IsLocal(mod.Slug);
		PackageType = mod.PackageType;

		// The workshop mod a local one looks like, which lends it a name and picture but is never an update for it.
		Match = local?.Listing;

		// Without the workshop's listing the saved name is used, and there is nothing to compare the version with.
		// The slug only shows for a mod that has no saved name and has never been seen in the workshop since names were saved.
		Name = listing?.Name ?? Match?.Name ?? mod.Name ?? mod.Slug;
		NotInWorkshop = IsLocal ? Match is null : workshopKnown && listing is null && otherTarget is null;
		IsRemoved = NotInWorkshop && !IsLocal;

		if (Match is not null)
		{
			DiffersFromWorkshop = local!.Match != DetectedModMatch.Identical;
			MatchText = DiffersFromWorkshop ? $"Differs from workshop version {Match.Version.Version}" : "Matches the workshop";

			// A workshop mod that is installed already would have its record replaced, so a second copy is left alone.
			CanInstallWorkshopVersion = DiffersFromWorkshop && !alreadyManaged;
		}

		ModUpdate? available = listing is null ? null : ModUpdates.Find(mod.Version, listing);
		UpdateAvailable = available is not null;
		UpdateVersion = available?.Version;
		UpdateText = available is null ? string.Empty : $"Update to {available.VersionText}";
		CanReturnToRecommended = listing is not null && ModUpdates.CanReturnToRecommended(mod.Version, listing);

		// The version of a local mod is only known when the loader has reported one.
		List<string> parts = Version.Length == 0 ? [] : [$"Version {Version}"];
		IReadOnlyList<string> authors = (listing ?? Match)?.Authors ?? (local?.Author is string author ? [author] : []);

		if (authors.Count > 0)
		{
			parts.Add("by " + string.Join(", ", authors));
		}

		if (local is not null)
		{
			parts.Add(local.FileName);
		}

		parts.Add("Installed " + mod.InstalledAt.LocalDateTime.ToString("d"));

		Details = string.Join(" · ", parts);
		SearchableText = string.Join('\n', [Name, local?.FileName, .. authors]);

		// The saved reference only stands in when there is no listing, because a listing without a picture means the mod no longer has one.
		if ((listing is null ? Match?.Thumbnail ?? mod.Thumbnail : listing.Thumbnail) is ThumbnailDto thumbnail)
		{
			_ = LoadThumbnailAsync(thumbnails, thumbnail);
		}

		UpdateCommand = new AsyncRelayCommand(() => update(this), canStart);
		UninstallCommand = new AsyncRelayCommand(() => uninstall(this), canStart);
		InstallWorkshopVersionCommand = new AsyncRelayCommand(() => installWorkshopVersion?.Invoke(this) ?? Task.CompletedTask, canStart);
		ReturnToRecommendedCommand = new AsyncRelayCommand(() => returnToRecommended?.Invoke(this) ?? Task.CompletedTask, canStart);
	}

	// Null until it has loaded, and for good if the mod has none or it could not be fetched.
	[ObservableProperty]
	public partial Bitmap? Thumbnail { get; set; }

	public string Slug { get; }

	// The game version it was installed for, when that is not the one installed now. Null otherwise.
	public string? OtherTarget { get; }

	public bool IsOtherTarget => OtherTarget is not null;

	public string OtherTargetText => $"Installed for {OtherTarget}";

	public string Name { get; }

	public string Version { get; }

	public string Details { get; }

	// What the search box looks through.
	public string SearchableText { get; }

	public bool IsDependency { get; }

	public bool UpdateAvailable { get; }

	public string UpdateText { get; }

	// Null when the update is the recommended release.
	public string? UpdateVersion { get; }

	public bool CanReturnToRecommended { get; }

	public IAsyncRelayCommand ReturnToRecommendedCommand { get; }

	public bool NotInWorkshop { get; }

	// Installed from a file on disk.
	public bool IsLocal { get; }

	// Came from the workshop, which no longer lists it.
	public bool IsRemoved { get; }

	public PackageType PackageType { get; }

	// Null unless this is a local mod that looks like a workshop one.
	public ManifestModDto? Match { get; }

	public bool HasMatch => Match is not null;

	public string MatchText { get; } = string.Empty;

	public bool DiffersFromWorkshop { get; }

	public bool MatchesWorkshop => HasMatch && !DiffersFromWorkshop;

	public bool CanInstallWorkshopVersion { get; }

	public IAsyncRelayCommand InstallWorkshopVersionCommand { get; }

	public IAsyncRelayCommand UpdateCommand { get; }

	public IAsyncRelayCommand UninstallCommand { get; }

	private async Task LoadThumbnailAsync(ThumbnailLoader thumbnails, ThumbnailDto thumbnail)
	{
		Thumbnail = await thumbnails.LoadAsync(thumbnail);
	}

	public void NotifyCanExecuteChanged()
	{
		UpdateCommand.NotifyCanExecuteChanged();
		UninstallCommand.NotifyCanExecuteChanged();
		InstallWorkshopVersionCommand.NotifyCanExecuteChanged();
		ReturnToRecommendedCommand.NotifyCanExecuteChanged();
	}
}
