using TLDWorkshop.Core.Models;

namespace TLDWorkshop.Core.Api;

public interface IWorkshopApiClient
{
	// A null target means the one this game is for. Another key is for looking at a different game version's mods, never for installing them.
	Task<ManifestDto> GetManifestAsync(string? target = null, CancellationToken cancellationToken = default);

	// The game versions the workshop has mods for.
	Task<IReadOnlyList<TargetDto>> GetTargetsAsync(CancellationToken cancellationToken = default);

	// Returns null when the slug does not exist.
	Task<ModDetailsDto?> GetModAsync(string slug, CancellationToken cancellationToken = default);

	// Returns null when the slug does not exist.
	Task<ModVersionsDto?> GetModVersionsAsync(string slug, string? target = null, CancellationToken cancellationToken = default);

	// Returns null when the active loader release ships no files for this root.
	Task<LoaderPackageInfo?> GetLoaderPackageInfoAsync(LoaderRoot root, CancellationToken cancellationToken = default);

	// Throws DownloadVerificationException if the SHA-256 does not match or the image is implausibly large, and leaves nothing at the destination.
	Task DownloadThumbnailAsync(ThumbnailDto thumbnail, string destinationPath, CancellationToken cancellationToken = default);

	// Throws DownloadVerificationException if the size or SHA-256 does not match, and leaves nothing at the destination.
	Task DownloadFileAsync(
		FileDto file,
		string destinationPath,
		IProgress<DownloadProgress>? progress = null,
		CancellationToken cancellationToken = default);
}
