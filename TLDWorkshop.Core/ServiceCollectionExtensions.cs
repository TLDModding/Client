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

		services.AddSingleton<IInstallStore>(provider => new TargetInstallStore(provider.GetRequiredService<ITargetProvider>(), target =>
		{
			paths.EnsureDataFolder();

			return new SqliteInstallStore(paths.StateDatabaseFor(target));
		}));

		services.AddSingleton<ISettingsService>(_ => new SettingsService(new JsonSettingsStore(paths.SettingsFile)));

		services.AddSingleton<IGameLocator, SteamGameLocator>();
		services.AddSingleton<IGameProcess, GameProcess>();

		services.AddSingleton(_ =>
		{
			GamePatchInspector unityInspector = new();

			return new EnginePatcher(unityInspector, new GamePatcher(unityInspector, paths.BackupFolder), new GodotPatcher(paths));
		});
		services.AddSingleton<IGamePatchInspector>(provider => provider.GetRequiredService<EnginePatcher>());
		services.AddSingleton<IGamePatcher>(provider => provider.GetRequiredService<EnginePatcher>());

		services.AddSingleton<GdreTool>();
		services.AddSingleton<ModsFolderLocator>();
		services.AddSingleton<IModsFolderScanner>(provider => new ModsFolderScanner(
			provider.GetRequiredService<IInstallStore>(),
			() => provider.GetRequiredService<ITargetProvider>().Current == GameTargets.Godot));

		services.AddSingleton<IModInventory>(provider => new ModInventory(
			provider.GetRequiredService<IInstallStore>(),
			provider.GetRequiredService<IModsFolderScanner>(),
			provider.GetRequiredService<ModsFolderLocator>(),
			() => provider.GetRequiredService<IModInstaller>()));

		// Resolving this is what needs the game on Linux, so commands that never install anything can run without it.
		// A new one each time, because the folder it installs to changes when Steam switches between the Unity and Godot games.
		services.AddTransient<IModInstaller>(provider =>
		{
			GameInstall? game = provider.GetRequiredService<IGameLocator>().Locate();

			return new ModInstaller(
				provider.GetRequiredService<IWorkshopApiClient>(),
				provider.GetRequiredService<IInstallStore>(),
				provider.GetRequiredService<IUserPrompter>(),
				RequireModsFolder(paths, game),
				provider.GetRequiredService<IGameProcess>(),
				provider.GetRequiredService<ITargetProvider>(),
				HookSourcesFor(game, provider.GetRequiredService<GdreTool>(), paths));
		});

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
				game => new LoaderInstaller(api, store, prompter, game.TargetKey, paths.LoaderFolder(game), RequireModsFolder(paths, game)),
				provider.GetRequiredService<IGameProcess>(),
				game => HookSourcesFor(game, provider.GetRequiredService<GdreTool>(), paths));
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

	private static GodotHookSources? HookSourcesFor(GameInstall? game, GdreTool gdre, ClientPaths paths)
	{
		return game?.Engine == GameEngine.Godot ? new GodotHookSources(gdre, paths, game) : null;
	}

	private static string RequireModsFolder(ClientPaths paths, GameInstall? game)
	{
		return paths.ModsFolder(game)
			?? throw new SetupBlockedException(SetupState.GameNotFound, "Could not find The Long Drive in any Steam library, and its mods folder cannot be worked out without it.");
	}
}
