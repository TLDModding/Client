using System.Collections.Concurrent;
using TLDWorkshop.Core.Api;
using TLDWorkshop.Core.Models;

namespace TLDWorkshop.Core.Install;

// Passes everything on to the records of the game version that is installed now, so the two never share or replace each other's.
public sealed class TargetInstallStore : IInstallStore
{
	private readonly ITargetProvider _targets;
	private readonly Func<string, IInstallStore> _open;
	private readonly ConcurrentDictionary<string, Lazy<IInstallStore>> _stores = new(StringComparer.Ordinal);

	public TargetInstallStore(ITargetProvider targets, Func<string, IInstallStore> open)
	{
		_targets = targets;
		_open = open;
	}

	private IInstallStore Current => _stores.GetOrAdd(_targets.Current, target => new Lazy<IInstallStore>(() => _open(target))).Value;

	public IReadOnlyList<InstalledMod> GetInstalledMods() => Current.GetInstalledMods();

	public InstalledMod? GetInstalledMod(string slug) => Current.GetInstalledMod(slug);

	public IReadOnlyList<InstalledFile> GetFiles(string slug) => Current.GetFiles(slug);

	public IReadOnlyList<InstalledFile> GetOwners(string path) => Current.GetOwners(path);

	public IReadOnlyList<string> GetDependents(string slug) => Current.GetDependents(slug);

	public void RecordInstall(InstalledMod mod, IReadOnlyList<InstalledFile> files, IReadOnlyList<string> dependencySlugs) => Current.RecordInstall(mod, files, dependencySlugs);

	public void SetListing(string slug, string name, ThumbnailDto? thumbnail) => Current.SetListing(slug, name, thumbnail);

	public void RemoveMod(string slug) => Current.RemoveMod(slug);

	public PatchRecord? GetPatchRecord() => Current.GetPatchRecord();

	public void RecordPatch(PatchRecord record) => Current.RecordPatch(record);

	public void ClearPatchRecord() => Current.ClearPatchRecord();
}
