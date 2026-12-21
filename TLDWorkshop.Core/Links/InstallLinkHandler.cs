using TLDWorkshop.Core.Api;
using TLDWorkshop.Core.Game;
using TLDWorkshop.Core.Install;
using TLDWorkshop.Core.Models;
using TLDWorkshop.Core.Settings;
using TLDWorkshop.Core.Setup;

namespace TLDWorkshop.Core.Links;

public sealed class InstallLinkHandler : IInstallLinkHandler
{
	private readonly IWorkshopApiClient _api;
	private readonly IInstallStore _store;
	private readonly ISettingsService _settings;
	private readonly ISetupService _setup;
	private readonly IUserPrompter _prompter;
	private readonly Func<IModInstaller> _installerFactory;
	private readonly IGameProcess _game;

	// The installer comes from a factory because creating one needs the game's folder on Linux, and a game that cannot be found should be reported by the status check first.
	public InstallLinkHandler(
		IWorkshopApiClient api,
		IInstallStore store,
		ISettingsService settings,
		ISetupService setup,
		IUserPrompter prompter,
		Func<IModInstaller> installerFactory,
		IGameProcess game)
	{
		_game = game;
		_api = api;
		_store = store;
		_settings = settings;
		_setup = setup;
		_prompter = prompter;
		_installerFactory = installerFactory;
	}

	public async Task<InstallResult> HandleAsync(
		string url,
		IProgress<OperationProgress>? progress = null,
		CancellationToken cancellationToken = default)
	{
		if (!InstallLinkParser.TryParse(url, out InstallLink? link, out string? error))
		{
			throw new InvalidLinkException(error);
		}

		// Checked before the user is asked anything, so they are not asked to confirm an install that cannot happen.
		_game.ThrowIfRunning();

		// Another process, such as the command line, may have changed the settings since this one last read them.
		_settings.Reload();

		// Checked before anything is looked up or asked, so a game that cannot be set up never gets as far as a confirmation.
		SetupStatus status = await _setup.GetStatusAsync(cancellationToken);
		SetupGate.ThrowIfBlocked(status);

		ModDetailsDto details = await _api.GetModAsync(link.Slug, cancellationToken) ?? throw new ModNotFoundException(link.Slug, null);
		string version = await ResolveVersionAsync(details, link.Version, cancellationToken);

		if (_settings.Get(SettingDefinitions.ConfirmWebInstalls))
		{
			WebInstallRequest request = new()
			{
				ModSlug = details.Slug,
				ModName = details.Name,
				Authors = details.Authors,
				Version = version,
				InstalledVersion = _store.GetInstalledMod(details.Slug)?.Version,
			};

			if (await _prompter.ResolveWebInstallAsync(request, cancellationToken) == WebInstallChoice.Cancel)
			{
				throw new InstallCancelledException();
			}
		}

		await SetupGate.EnsureReadyAsync(_setup, _prompter, status, details.Slug, details.Name, progress, cancellationToken);

		return await _installerFactory().InstallAsync(details.Slug, link.Version is null ? null : version, progress, cancellationToken);
	}

	// Returns the version as the backend spells it, so what the user is shown matches what is installed.
	private async Task<string> ResolveVersionAsync(ModDetailsDto details, string? requested, CancellationToken cancellationToken)
	{
		if (requested is null)
		{
			return details.Version.Version;
		}

		ModVersionsDto? versions = await _api.GetModVersionsAsync(details.Slug, cancellationToken: cancellationToken);
		VersionDto? match = versions?.Versions.FirstOrDefault(v => string.Equals(v.Version, requested, StringComparison.OrdinalIgnoreCase));

		return match?.Version ?? throw new ModNotFoundException(details.Slug, requested);
	}
}
