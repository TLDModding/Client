using Microsoft.Extensions.DependencyInjection;
using TLDWorkshop.Core.Api;
using TLDWorkshop.Core.Catalog;
using TLDWorkshop.Core.Discovery;
using TLDWorkshop.Core.Game;
using TLDWorkshop.Core.Install;
using TLDWorkshop.Core.Links;
using TLDWorkshop.Core.Settings;
using TLDWorkshop.Core.Setup;
using TLDWorkshop.Core.Updates;

namespace TLDWorkshop.Core;

public static class ServiceCollectionExtensions
{
	// Everything except IUserPrompter is registered here, because only the host knows how to ask its user a question.
	public static IServiceCollection AddWorkshopCore(this IServiceCollection services, ClientPaths paths, Uri backendUrl)
	{
		services.AddSingleton(paths);
		services.AddSingleton<IUpdateService, UpdateService>();
		services.AddSingleton(_ => new HttpClient { BaseAddress = backendUrl });
		services.AddSingleton<ITargetProvider>(provider => new GameTargetProvider(provider.GetRequiredService<IGameLocator>()));
		services.AddSingleton<IWorkshopApiClient>(provider => new WorkshopApiClient(
			provider.GetRequiredService<HttpClient>(),
			provider.GetRequiredService<ITargetProvider>()));

		services.AddSingleton<IModCatalog>(provider => new ModCatalog(
			provider.GetRequiredService<IWorkshopApiClient>(),
			provider.GetRequiredService<ITargetProvider>()));
		services.AddSingleton<IThumbnailCache>(provider => new ThumbnailCache(provider.GetRequiredService<IWorkshopApiClient>(), paths));

		services.AddSingleton<IInstallStore>(_ =>
		{
			paths.EnsureDataFolder();

			return new SqliteInstallStore(paths.StateDatabase);
		});

		services.AddSingleton<ISettingsService>(_ => new SettingsService(new JsonSettingsStore(paths.SettingsFile)));

		services.AddSingleton<IGameLocator, SteamGameLocator>();
		services.AddSingleton<IGameProcess, GameProcess>();
		services.AddSingleton<IGamePatchInspector, GamePatchInspector>();
		services.AddSingleton<ModsFolderLocator>();
		services.AddSingleton<IModsFolderScanner>(provider => new ModsFolderScanner(provider.GetRequiredService<IInstallStore>()));

		services.AddSingleton<IModInventory>(provider => new ModInventory(
			provider.GetRequiredService<IInstallStore>(),
			provider.GetRequiredService<IModsFolderScanner>(),
			provider.GetRequiredService<ModsFolderLocator>(),
			() => provider.GetRequiredService<IModInstaller>()));

		services.AddSingleton<IGamePatcher>(provider => new GamePatcher(provider.GetRequiredService<IGamePatchInspector>(), paths.BackupFolder));

		// Resolving this is what needs the game on Linux, so commands that never install anything can run without it.
		services.AddSingleton<IModInstaller>(provider => new ModInstaller(
			provider.GetRequiredService<IWorkshopApiClient>(),
			provider.GetRequiredService<IInstallStore>(),
			provider.GetRequiredService<IUserPrompter>(),
			RequireModsFolder(paths, provider.GetRequiredService<IGameLocator>().Locate()?.InstallDirectory),
			provider.GetRequiredService<IGameProcess>(),
			provider.GetRequiredService<ITargetProvider>()));

		services.AddSingleton<ISetupService>(provider =>
		{
			IWorkshopApiClient api = provider.GetRequiredService<IWorkshopApiClient>();
			IInstallStore store = provider.GetRequiredService<IInstallStore>();
			IUserPrompter prompter = provider.GetRequiredService<IUserPrompter>();

			return new SetupService(
				store,
				prompter,
				provider.GetRequiredService<IGameLocator>(),
				provider.GetRequiredService<IGamePatchInspector>(),
				provider.GetRequiredService<IGamePatcher>(),
				provider.GetRequiredService<ISettingsService>(),
				gameFolder => new LoaderInstaller(api, store, prompter, gameFolder, RequireModsFolder(paths, gameFolder)),
				provider.GetRequiredService<IGameProcess>());
		});

		services.AddSingleton<ILinkRelay>(_ => new LinkRelay(paths));

		// The installer is created on demand, so a game that cannot be found is reported by the setup status and not by building this.
		services.AddSingleton<IInstallLinkHandler>(provider => new InstallLinkHandler(
			provider.GetRequiredService<IWorkshopApiClient>(),
			provider.GetRequiredService<IInstallStore>(),
			provider.GetRequiredService<ISettingsService>(),
			provider.GetRequiredService<ISetupService>(),
			provider.GetRequiredService<IUserPrompter>(),
			() => provider.GetRequiredService<IModInstaller>(),
			provider.GetRequiredService<IGameProcess>()));

		return services;
	}

	private static string RequireModsFolder(ClientPaths paths, string? gameDirectory)
	{
		return paths.ModsFolder(gameDirectory)
			?? throw new SetupBlockedException(SetupState.GameNotFound, "Could not find The Long Drive in any Steam library, and its mods folder cannot be worked out without it.");
	}
}
