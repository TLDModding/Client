using TLDWorkshop.Core.Install;

namespace TLDWorkshop.Core.Models;

public sealed record FileDto
{
	// Relative to the backend's root, so it must be resolved against the configured base address.
	public required string Url { get; init; }

	public required string Name { get; init; }

	public required PackageType PackageType { get; init; }

	public required long Size { get; init; }

	public required string Sha256 { get; init; }

	// What a zip extracts to. Only the manifest carries it, and it is null for a dll.
	public IReadOnlyList<PackageFileDto>? Contents { get; init; }

	// The files this package puts in the Mods folder. A dll or a Godot mod is one file, and goes by the name given. Empty if the backend did not say what is in a zip.
	public IReadOnlyList<PackageFileDto> InstalledFiles(string fileName)
	{
		// A Godot mod stays zipped, so what is inside it never reaches the folder.
		if (Contents is not null && GodotPackage.Is(Contents.Select(file => file.Path)))
		{
			return [new PackageFileDto { Path = fileName, Sha256 = Sha256 }];
		}

		return PackageType == PackageType.Dll
			? [new PackageFileDto { Path = fileName, Sha256 = Sha256 }]
			: Contents ?? [];
	}
}
