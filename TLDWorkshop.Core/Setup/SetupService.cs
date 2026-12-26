using TLDWorkshop.Core.Game;
using TLDWorkshop.Core.Install;
using TLDWorkshop.Core.Models;
using TLDWorkshop.Core.Settings;

namespace TLDWorkshop.Core.Setup;

public sealed class SetupService : ISetupService
{
	private const string PatchingLabel = "Patching the game";
	private const string UnpatchingLabel = "Unpatching the game";
	private const string HooksLabel = "Reading the game's scripts";

	private readonly IInstallStore _store;
	private readonly IUserPrompter _prompter;
	private readonly IGameLocator _locator;
	private readonly IGamePatchInspector _inspector;
	private readonly IGamePatcher _patcher;
	private readonly ISettingsService _settings;
	private readonly Func<GameInstall, ILoaderInstaller> _loaderFactory;
	private readonly IGameProcess _gameProcess;
	private readonly Func<GameInstall, GodotHookSources?> _hooksFactory;

	// Two operations editing the same game at once could leave it half changed, so a second caller is turned away instead of queued.
	private readonly SemaphoreSlim _gate = new(1, 1);

	// The factory takes the game, so the loader is always installed into the same game that is being patched.
	public SetupService(
		IInstallStore store,
		IUserPrompter prompter,
		IGameLocator locator,
		IGamePatchInspector inspector,
		IGamePatcher patcher,
		ISettingsService settings,
		Func<GameInstall, ILoaderInstaller> loaderFactory,
		IGameProcess gameProcess,
		Func<GameInstall, GodotHookSources?> hooksFactory)
	{
		_hooksFactory = hooksFactory;
		_gameProcess = gameProcess;
		_store = store;
		_prompter = prompter;
		_locator = locator;
		_inspector = inspector;
		_patcher = patcher;
		_settings = settings;
		_loaderFactory = loaderFactory;
	}

	public async Task<SetupStatus> GetStatusAsync(CancellationToken cancellationToken = default)
	{
		GameInstall? game = _locator.Locate();

		if (game is null)
		{
			return new SetupStatus { State = SetupState.GameNotFound };
		}

		PatchReport patch = _inspector.Inspect(game);
		PatchRecord? record = GetRecordFor(game);
		bool loaderInstalled = _store.GetInstalledMod(LoaderSlugs.For(LoaderRoot.Game)) is not null;

		// With nothing installed there are no tracked files to compare, so the hashing is skipped.
		IReadOnlyList<LoaderFileProblem> problems = loaderInstalled
			? await _loaderFactory(game).VerifyAsync(cancellationToken)
			: Array.Empty<LoaderFileProblem>();

		SetupState state = DetermineState(game, patch, loaderInstalled, problems, record);

		// Its patch is outside the game folder and survives a game update, but what its mods took from the game does not.
		if (state == SetupState.Ready && _hooksFactory(game)?.NeedsUpdate() == true)
		{
			state = SetupState.NeedsRepatch;
		}

		return new SetupStatus
		{
			State = state,
			Game = game,
			Patch = patch,
			LastPatch = record,
			LoaderInstalled = loaderInstalled,
			LoaderProblems = problems,
		};
	}

	public async Task<bool> IsLoaderUpdateAvailableAsync(CancellationToken cancellationToken = default)
	{
		GameInstall? game = _locator.Locate();

		if (game is null)
		{
			return false;
		}

		return await _loaderFactory(game).IsUpdateAvailableAsync(cancellationToken);
	}

	public Task<SetupStatus> SetUpAsync(IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default)
	{
		return RunExclusiveAsync(() => SetUpCoreAsync(repair: false, progress, cancellationToken), cancellationToken);
	}

	public Task<SetupStatus> RepairAsync(IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default)
	{
		return RunExclusiveAsync(() => SetUpCoreAsync(repair: true, progress, cancellationToken), cancellationToken);
	}

	public async Task<SetupStatus> ApplyAutoRepatchAsync(
		IProgress<OperationProgress>? progress = null,
		CancellationToken cancellationToken = default)
	{
		SetupStatus status = await GetStatusAsync(cancellationToken);

		// Having turned the setting on is the user's consent to editing the game's assembly, which is why this is the one path that does not ask.
		if (status.State != SetupState.NeedsRepatch || !_settings.Get(SettingDefinitions.AutoRepatch))
		{
			return status;
		}

		return await RepatchAsync(progress, cancellationToken);
	}

	public Task<SetupStatus> RepatchAsync(IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default)
	{
		return RunExclusiveAsync(() => RepatchCoreAsync(progress, cancellationToken), cancellationToken);
	}

	public Task<SetupStatus> RemoveAsync(IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default)
	{
		return RunExclusiveAsync(() => RemoveCoreAsync(progress, cancellationToken), cancellationToken);
	}

	private static SetupState DetermineState(
		GameInstall game,
		PatchReport patch,
		bool loaderInstalled,
		IReadOnlyList<LoaderFileProblem> problems,
		PatchRecord? record)
	{
		if (game.Branch == GameBranch.Beta)
		{
			return SetupState.UnsupportedBranch;
		}

		if (patch.State == PatchState.Incompatible)
		{
			return SetupState.IncompatibleGame;
		}

		// A game patched by the old client lands here too, because the loader is not tracked yet, and setup then installs it with the usual conflict prompt.
		if (!loaderInstalled)
		{
			return SetupState.NotSetUp;
		}

		if (patch.State == PatchState.Patched)
		{
			return problems.Count == 0 ? SetupState.Ready : SetupState.LoaderIncomplete;
		}

		// Without a record the game was never patched by this client, so an unpatched game is not a regression.
		return record is not null ? SetupState.NeedsRepatch : SetupState.NotSetUp;
	}

	private static bool SameDirectory(string first, string second)
	{
		return string.Equals(
			Path.TrimEndingDirectorySeparator(Path.GetFullPath(first)),
			Path.TrimEndingDirectorySeparator(Path.GetFullPath(second)),
			StringComparison.OrdinalIgnoreCase);
	}

	private static string ReasonFor(Exception exception)
	{
		// Their own messages say nothing was changed, which would contradict the earlier step that was kept.
		return exception is InstallCancelledException or UninstallCancelledException ? "It was cancelled." : exception.Message;
	}

	private async Task<SetupStatus> RunExclusiveAsync(Func<Task> operation, CancellationToken cancellationToken)
	{
		if (!await _gate.WaitAsync(0, cancellationToken))
		{
			throw new InvalidOperationException("Another setup operation is already running.");
		}

		try
		{
			_gameProcess.ThrowIfRunning();

			await operation();

			return await GetStatusAsync(cancellationToken);
		}
		finally
		{
			_gate.Release();
		}
	}

	private async Task SetUpCoreAsync(bool repair, IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
	{
		GameInstall game = RequireGame();
		bool needsPatch = InspectForPatching(game).State != PatchState.Patched;

		ILoaderInstaller loader = _loaderFactory(game);
		GodotHookSources? hooks = HooksToUpdate(game);
		int patchStep = loader.StepCount + 1;
		int stepCount = loader.StepCount + (needsPatch ? 1 : 0) + (hooks is null ? 0 : 1);
		OffsetProgress? loaderProgress = OffsetProgress.Create(progress, 0, stepCount);

		LoaderInstallResult result = repair
			? await loader.RepairAsync(loaderProgress, cancellationToken)
			: await loader.InstallAsync(loaderProgress, cancellationToken);

		if (needsPatch)
		{
			bool loaderChanged = result.Roots.Any(root => root.Outcome is LoaderRootOutcome.Installed or LoaderRootOutcome.Updated or LoaderRootOutcome.Removed);

			await PatchAsync(game, loaderChanged ? "installing the loader" : null, patchStep, stepCount, progress, cancellationToken);
		}

		RecordPatch(game, applied: needsPatch);

		if (hooks is not null)
		{
			await UpdateHooksAsync(hooks, stepCount, stepCount, progress, cancellationToken);
		}
	}

	private GodotHookSources? HooksToUpdate(GameInstall game)
	{
		return _hooksFactory(game) is GodotHookSources hooks && hooks.NeedsUpdate() ? hooks : null;
	}

	private static async Task UpdateHooksAsync(GodotHookSources hooks, int step, int stepCount, IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
	{
		try
		{
			await hooks.UpdateAsync(StepProgress.Start(progress, HooksLabel, step, stepCount), cancellationToken);
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			// The loader works without them, and only the mods that hook the game's scripts are held back.
			throw new SetupPartialException(HooksLabel, "setting up the loader", ReasonFor(ex), ex);
		}
	}

	private async Task RepatchCoreAsync(IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
	{
		GameInstall game = RequireGame();
		bool needsPatch = InspectForPatching(game).State != PatchState.Patched;
		GodotHookSources? hooks = HooksToUpdate(game);

		if (needsPatch)
			await PatchAsync(game, null, 1, hooks is null ? 1 : 2, progress, cancellationToken);

		RecordPatch(game, applied: needsPatch);

		if (hooks is not null)
			await UpdateHooksAsync(hooks, needsPatch ? 2 : 1, needsPatch ? 2 : 1, progress, cancellationToken);
	}

	private async Task RemoveCoreAsync(IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
	{
		GameInstall game = RequireGame();

		// Anything that is patched can be unpatched, even on the beta branch or on a game where some other target has gone missing.
		// The targets are looked at as well as the state, because a Unity game missing one of them only counts as incompatible.
		PatchReport report = _inspector.Inspect(game);
		bool needsUnpatch = report.State is PatchState.Patched or PatchState.PartiallyPatched || report.Targets.Any(target => target.IsPatched);

		ILoaderInstaller loader = _loaderFactory(game);
		int stepCount = loader.StepCount + (needsUnpatch ? 1 : 0);

		if (needsUnpatch)
		{
			progress?.Report(new OperationProgress { Label = UnpatchingLabel, Step = 1, StepCount = stepCount });

			await Task.Run(() => _patcher.Unpatch(game), cancellationToken);
		}

		// The loader files must outlive the patch, because a patched game without them will not start, so they only go once the unpatch is done.
		_store.ClearPatchRecord();

		try
		{
			await loader.UninstallAsync(OffsetProgress.Create(progress, needsUnpatch ? 1 : 0, stepCount), cancellationToken);
			_hooksFactory(game)?.Clear();
		}
		catch (Exception ex) when (needsUnpatch && ex is not OperationCanceledException)
		{
			throw new SetupPartialException("Removing the loader files", "unpatching the game", ReasonFor(ex), ex);
		}
	}

	private async Task PatchAsync(
		GameInstall game,
		string? completedBefore,
		int step,
		int stepCount,
		IProgress<OperationProgress>? progress,
		CancellationToken cancellationToken)
	{
		progress?.Report(new OperationProgress { Label = PatchingLabel, Step = step, StepCount = stepCount });

		try
		{
			await Task.Run(() => _patcher.Patch(game), cancellationToken);
		}
		catch (Exception ex) when (completedBefore is not null && ex is not OperationCanceledException)
		{
			// The loader stays in place, because it is valid on its own and the game does not call it while unpatched.
			throw new SetupPartialException(PatchingLabel, completedBefore, ReasonFor(ex), ex);
		}
	}

	private GameInstall RequireGame()
	{
		return _locator.Locate()
			?? throw new SetupBlockedException(SetupState.GameNotFound, "Could not find The Long Drive in any Steam library.");
	}

	// Refuses a game that cannot be patched before anything is downloaded, so the loader is never installed into a game that will not use it.
	private PatchReport InspectForPatching(GameInstall game)
	{
		if (game.Branch == GameBranch.Beta)
		{
			GameBranchNotSupportedException unsupported = new(game.Branch);

			throw new SetupBlockedException(SetupState.UnsupportedBranch, unsupported.Message, unsupported);
		}

		PatchReport report = _inspector.Inspect(game);

		if (report.State == PatchState.Incompatible)
		{
			string missing = string.Join(", ", report.Targets.Where(target => !target.MethodFound).Select(target => $"{target.Target.TypeName}.{target.Target.MethodName}"));

			throw new SetupBlockedException(SetupState.IncompatibleGame, $"The game has no {missing} to patch, so it has probably been updated and the client needs an update too.");
		}

		return report;
	}

	private PatchRecord? GetRecordFor(GameInstall game)
	{
		PatchRecord? record = _store.GetPatchRecord();

		return record is not null && SameDirectory(record.GameDirectory, game.InstallDirectory) ? record : null;
	}

	private void RecordPatch(GameInstall game, bool applied)
	{
		PatchRecord? existing = GetRecordFor(game);

		// An unchanged record is left alone so its timestamp keeps saying when the patch was applied or first taken over.
		if (!applied && existing is not null && existing.BuildId == game.BuildId)
		{
			return;
		}

		_store.RecordPatch(new PatchRecord
		{
			GameDirectory = game.InstallDirectory,
			Branch = game.Branch,
			BuildId = game.BuildId,
			PatchedAt = DateTimeOffset.UtcNow,
		});
	}
}
