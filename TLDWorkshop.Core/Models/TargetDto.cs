namespace TLDWorkshop.Core.Models;

// A game version the workshop has mods for, as listed by /api/targets.
public sealed record TargetDto
{
	public required string Key { get; init; }

	public required string Name { get; init; }

	public bool IsDefault { get; init; }
}
