using TLDWorkshop.Core.Models;

namespace TLDWorkshop.Core.Install;

public sealed record InstalledMod
{
	public required string Slug { get; init; }

	// The name the workshop listed it under, kept so it can be shown offline or after the mod has been removed from the workshop.
	// Null for the loader, and for a mod installed before names were saved until a name has been filled in.
	public string? Name { get; init; }

	// Saved for the same reason, so a picture already downloaded can still be found in the cache.
	public ThumbnailDto? Thumbnail { get; init; }

	public required string Version { get; init; }

	public required PackageType PackageType { get; init; }

	public required DateTimeOffset InstalledAt { get; init; }

	// The game version it was installed for. Null for a mod installed before the workshop had more than one,
	// and for one that did not come from the workshop. Use IsFor to compare, which knows what null means.
	public string? Target { get; init; }

	// Whether it can be used with this game version. A mod with no target was installed for Unity stable, the only one there was.
	public bool IsFor(string target)
	{
		return string.Equals(Target ?? Game.GameTargets.UnityStable, target, StringComparison.Ordinal);
	}

	// True when it was installed only because another mod needed it, and not asked for directly.
	public bool IsDependency { get; init; }
}
