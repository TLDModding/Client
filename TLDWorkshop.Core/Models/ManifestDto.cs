namespace TLDWorkshop.Core.Models;

public sealed record ManifestDto
{
	public required IReadOnlyList<ManifestModDto> Mods { get; init; }

	// The game version these mods are for. Not required, so a server from before targets still loads.
	public string? Target { get; init; }
}
