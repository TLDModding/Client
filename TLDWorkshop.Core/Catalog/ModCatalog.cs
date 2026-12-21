using TLDWorkshop.Core.Api;
using TLDWorkshop.Core.Models;

namespace TLDWorkshop.Core.Catalog;

public sealed class ModCatalog : IModCatalog
{
	private readonly IWorkshopApiClient _api;
	private readonly SemaphoreSlim _gate = new(1, 1);

	private readonly ITargetProvider? _targets;

	private volatile IReadOnlyList<ManifestModDto>? _mods;

	// The game version the cached mods are for, so a switch of game version is not answered from the old list.
	private string? _modsTarget;

	public ModCatalog(IWorkshopApiClient api, ITargetProvider? targets = null)
	{
		_api = api;
		_targets = targets;
	}

	public async Task<IReadOnlyList<ManifestModDto>> GetModsAsync(bool refresh = false, CancellationToken cancellationToken = default)
	{
		IReadOnlyList<ManifestModDto>? cached = _mods;

		if (cached is not null && !refresh && IsCurrent())
		{
			return cached;
		}

		// One fetch at a time, so a screen and a link handler asking together do not download the manifest twice.
		await _gate.WaitAsync(cancellationToken);

		try
		{
			// Another caller may have loaded it while this one waited, but a refresh that was asked for still goes ahead.
			if (_mods is not null && !refresh && IsCurrent())
			{
				return _mods;
			}

			string? target = _targets?.Current;
			ManifestDto manifest = await _api.GetManifestAsync(cancellationToken: cancellationToken);
			_mods = manifest.Mods;
			_modsTarget = target;

			return manifest.Mods;
		}
		finally
		{
			_gate.Release();
		}
	}

	private bool IsCurrent()
	{
		return _targets is null || string.Equals(_modsTarget, _targets.Current, StringComparison.Ordinal);
	}
}
