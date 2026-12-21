using System.ComponentModel;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TLDWorkshop.Core.Api;
using TLDWorkshop.Core.Models;
using TLDWorkshop.Ui.Services;

namespace TLDWorkshop.Ui.ViewModels;

// The overlay that shows one mod in full. Everything but the other versions comes from the listing, so it opens at once.
public sealed partial class ModDetailsViewModel : ViewModelBase
{
	private readonly Func<string?, string, Task> _install;
	private readonly Func<bool> _canStart;
	private readonly CancellationTokenSource _closed = new();
	private readonly Action _close;

	// The install delegate takes a version, null for the current one, and the version's text for the status bar.
	public ModDetailsViewModel(
		BrowseModViewModel mod,
		IReadOnlyList<string> dependencies,
		ThumbnailLoader thumbnails,
		Func<string?, string, Task> install,
		Func<bool> canStart,
		Action close,
		Func<Task> returnToRecommended)
	{
		Mod = mod;
		Dependencies = dependencies;
		_install = install;
		_canStart = canStart;
		_close = close;

		VersionDto current = mod.Listing.Version;
		Summary = $"Version {current.Version} · {current.Date:d} · {FormatSize(current.File.Size)}";

		// The row's picture stands in until this one is ready.
		Picture = mod.Thumbnail;

		if (mod.Listing.Thumbnail is ThumbnailDto thumbnail)
		{
			_ = LoadPictureAsync(thumbnails, thumbnail);
		}

		PrimaryCommand = new AsyncRelayCommand(() => _install(null, mod.Listing.Version.Version), canStart);
		ReturnToRecommendedCommand = new AsyncRelayCommand(returnToRecommended, canStart);
		Mod.PropertyChanged += OnModChanged;
	}

	public BrowseModViewModel Mod { get; }

	public string Summary { get; }

	public string Description => Mod.Listing.Description;

	public string? Category => Mod.Listing.Category;

	public bool HasCategory => !string.IsNullOrWhiteSpace(Category);

	public IReadOnlyList<string> Dependencies { get; }

	public bool HasDependencies => Dependencies.Count > 0;

	public string DependenciesText => string.Join(", ", Dependencies);

	[ObservableProperty]
	public partial Bitmap? Picture { get; set; }

	[ObservableProperty]
	public partial IReadOnlyList<ModVersionViewModel> Versions { get; set; } = Array.Empty<ModVersionViewModel>();

	[ObservableProperty]
	public partial string VersionsStatus { get; set; } = "Loading versions";

	[ObservableProperty]
	public partial bool HasVersionsStatus { get; set; } = true;

	// The main button installs the current version, so it goes once that is the version installed.
	public bool ShowPrimary => !Mod.IsInstalled || Mod.UpdateAvailable || Mod.IsFound;

	public string PrimaryText => Mod.UpdateAvailable ? Mod.UpdateText : Mod.IsFound ? "Install workshop version" : "Install";

	public IAsyncRelayCommand PrimaryCommand { get; }

	public IAsyncRelayCommand ReturnToRecommendedCommand { get; }

	[RelayCommand]
	private void Close() => _close();

	// Never throws, because nothing is there to catch.
	public async Task LoadVersionsAsync(IWorkshopApiClient api, string? target = null)
	{
		try
		{
			ModVersionsDto? result = await api.GetModVersionsAsync(Mod.Listing.Slug, target, _closed.Token);

			if (result is null || result.Versions.Count == 0)
			{
				VersionsStatus = "No versions were found.";

				return;
			}

			Versions = result.Versions
				.OrderByDescending(version => version.Date)
				.Select(version => new ModVersionViewModel(
					version,
					string.Equals(version.Version, result.RecommendedVersion, StringComparison.OrdinalIgnoreCase),
					row => _install(row.Version, row.Version),
					_canStart))
				.ToList();

			HasVersionsStatus = false;
			MarkInstalledVersion();
		}
		catch (OperationCanceledException) when (_closed.IsCancellationRequested)
		{
		}
		catch (Exception)
		{
			// The rest of the details are still good, so this is said in place rather than in a dialog.
			VersionsStatus = "Could not load the other versions.";
		}
	}

	public void NotifyCanExecuteChanged()
	{
		PrimaryCommand.NotifyCanExecuteChanged();
		ReturnToRecommendedCommand.NotifyCanExecuteChanged();

		foreach (ModVersionViewModel version in Versions)
		{
			version.InstallCommand.NotifyCanExecuteChanged();
		}
	}

	public void Detach()
	{
		Mod.PropertyChanged -= OnModChanged;
		_closed.Cancel();
	}

	public static string FormatSize(long bytes)
	{
		return bytes switch
		{
			< 1024 => $"{bytes} B",
			< 1024 * 1024 => $"{bytes / 1024.0:0} KB",
			_ => $"{bytes / (1024.0 * 1024.0):0.0} MB",
		};
	}

	private void OnModChanged(object? sender, PropertyChangedEventArgs e)
	{
		OnPropertyChanged(nameof(ShowPrimary));
		OnPropertyChanged(nameof(PrimaryText));
		MarkInstalledVersion();
	}

	private void MarkInstalledVersion()
	{
		foreach (ModVersionViewModel version in Versions)
		{
			version.IsInstalled = string.Equals(version.Version, Mod.InstalledVersion, StringComparison.OrdinalIgnoreCase);
		}
	}

	private async Task LoadPictureAsync(ThumbnailLoader thumbnails, ThumbnailDto thumbnail)
	{
		Picture = await thumbnails.LoadAsync(thumbnail, ThumbnailLoader.LargeWidth) ?? Picture;
	}
}
