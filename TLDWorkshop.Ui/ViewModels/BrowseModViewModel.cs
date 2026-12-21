using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TLDWorkshop.Core.Install;
using TLDWorkshop.Core.Models;
using TLDWorkshop.Ui.Services;

namespace TLDWorkshop.Ui.ViewModels;

// One workshop mod on the Browse screen. It lives as long as the listing it was made from, and only what is installed changes, so the list keeps its place when something is installed.
public sealed partial class BrowseModViewModel : ObservableObject
{
	public BrowseModViewModel(
		ManifestModDto listing,
		ThumbnailLoader thumbnails,
		Func<BrowseModViewModel, Task> open,
		Func<BrowseModViewModel, Task> install,
		Func<bool> canStart)
	{
		Listing = listing;
		Authors = listing.Authors.Count > 0 ? "by " + string.Join(", ", listing.Authors) : string.Empty;

		List<string> parts = [$"Version {listing.Version.Version}"];

		if (Authors.Length > 0)
		{
			parts.Add(Authors);
		}

		if (!string.IsNullOrWhiteSpace(listing.Category))
		{
			parts.Add(listing.Category);
		}

		parts.Add($"Updated {listing.Version.Date:d}");

		Details = string.Join(" · ", parts);

		OpenCommand = new AsyncRelayCommand(() => open(this));
		InstallCommand = new AsyncRelayCommand(() => install(this), canStart);

		if (listing.Thumbnail is ThumbnailDto thumbnail)
		{
			_ = LoadThumbnailAsync(thumbnails, thumbnail);
		}
	}

	public ManifestModDto Listing { get; }

	public string Name => Listing.Name;

	public string Authors { get; }

	public string Details { get; }

	// Null until it has loaded, and for good if the mod has none or it could not be fetched.
	[ObservableProperty]
	public partial Bitmap? Thumbnail { get; set; }

	// The version this client installed, or null if it did not install the mod.
	[ObservableProperty]
	[NotifyPropertyChangedFor(nameof(IsInstalled), nameof(CanInstall), nameof(BadgeText), nameof(UpdateAvailable), nameof(UpdateText), nameof(CanReturnToRecommended))]
	public partial string? InstalledVersion { get; set; }

	// A copy is in the Mods folder that this client did not install.
	[ObservableProperty]
	[NotifyPropertyChangedFor(nameof(IsInstalled), nameof(CanInstall), nameof(BadgeText))]
	public partial bool IsFound { get; set; }

	// The mod is for a different game version than the one installed, so it can be looked at but not installed.
	[ObservableProperty]
	[NotifyPropertyChangedFor(nameof(CanInstall))]
	public partial bool ViewOnly { get; set; }

	public bool IsInstalled => InstalledVersion is not null || IsFound;

	public bool CanInstall => !IsInstalled && !ViewOnly;

	public string BadgeText => InstalledVersion is not null ? "Installed" : "In your Mods folder";

	// The same rule as the Installed screen.
	public ModUpdate? Update => InstalledVersion is null ? null : ModUpdates.Find(InstalledVersion, Listing);

	public bool UpdateAvailable => Update is not null;

	public bool CanReturnToRecommended => InstalledVersion is not null && ModUpdates.CanReturnToRecommended(InstalledVersion, Listing);

	public string UpdateText => Update is ModUpdate update ? $"Update to {update.VersionText}" : string.Empty;

	public IAsyncRelayCommand OpenCommand { get; }

	public IAsyncRelayCommand InstallCommand { get; }

	private async Task LoadThumbnailAsync(ThumbnailLoader thumbnails, ThumbnailDto thumbnail)
	{
		// The grid shows pictures much larger than a list row does.
		Thumbnail = await thumbnails.LoadAsync(thumbnail, ThumbnailLoader.LargeWidth);
	}
}
