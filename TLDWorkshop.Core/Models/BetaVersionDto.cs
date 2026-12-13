namespace TLDWorkshop.Core.Models;

public sealed record BetaVersionDto
{
	public required string Version { get; init; }

	// Uploaded after the recommended release.
	public required bool NewerThanRecommended { get; init; }
}
