namespace TLDWorkshop.Core.Models;

public sealed record ModDetailsDto
{
	public required string Slug { get; init; }

	public required string Name { get; init; }

	public required IReadOnlyList<string> Authors { get; init; }

	public required string Description { get; init; }

	public string? Category { get; init; }

	public ThumbnailDto? Thumbnail { get; init; }

	public required VersionDto Version { get; init; }

	public required IReadOnlyList<DependencyDto> Dependencies { get; init; }

	public required int VersionCount { get; init; }

	// The game version this is for, and every one the mod is available on. Not required, so a server from before targets still loads.
	public string? Target { get; init; }

	public IReadOnlyList<string> Targets { get; init; } = [];
}
