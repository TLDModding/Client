namespace TLDWorkshop.Core.Models;

public sealed record ModVersionsDto
{
	public required string Slug { get; init; }

	public required string RecommendedVersion { get; init; }

	public required IReadOnlyList<VersionDto> Versions { get; init; }

	public string? Target { get; init; }
}
