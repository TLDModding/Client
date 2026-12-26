using TLDWorkshop.Core.Game;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TLDWorkshop.Core.Api;
using TLDWorkshop.Core.Diagnostics;
using TLDWorkshop.Core.Install;
using TLDWorkshop.Core.Models;
using TLDWorkshop.Core.Setup;
using TLDWorkshop.Ui.Dialogs;
using TLDWorkshop.Ui.Services;

namespace TLDWorkshop.Ui.ViewModels;

public sealed partial class GameViewModel : ViewModelBase
{
	private readonly ISetupService _setup;
	private readonly OperationRunner _operations;
	private readonly DialogHostViewModel _dialogs;

	private bool _loaderInstalled;

	public GameViewModel(ISetupService setup, OperationRunner operations, DialogHostViewModel dialogs)
	{
		_setup = setup;
		_operations = operations;
		_dialogs = dialogs;

		// The buttons are disabled while an operation runs, and the command has to be told when that changes.
		_operations.PropertyChanged += (_, e) =>
		{
			if (e.PropertyName == nameof(OperationRunner.IsRunning))
			{
				RefreshCommand.NotifyCanExecuteChanged();
				SetUpCommand.NotifyCanExecuteChanged();
				RepatchCommand.NotifyCanExecuteChanged();
				RepairCommand.NotifyCanExecuteChanged();
				UpdateLoaderCommand.NotifyCanExecuteChanged();
				RemoveCommand.NotifyCanExecuteChanged();
			}
		};
	}

	[ObservableProperty]
	public partial string StatusLabel { get; set; } = "Checking";

	[ObservableProperty]
	public partial bool IsGood { get; set; }

	[ObservableProperty]
	public partial bool IsWarning { get; set; }

	[ObservableProperty]
	public partial bool IsBad { get; set; }

	[ObservableProperty]
	public partial string Message { get; set; } = string.Empty;

	[ObservableProperty]
	public partial string GameFolder { get; set; } = "-";

	[ObservableProperty]
	public partial string Branch { get; set; } = "-";

	[ObservableProperty]
	public partial string LoaderText { get; set; } = "-";

	[ObservableProperty]
	public partial string LoaderUpdateText { get; set; } = string.Empty;

	[ObservableProperty]
	public partial IReadOnlyList<string> Problems { get; set; } = Array.Empty<string>();

	[ObservableProperty]
	public partial bool HasProblems { get; set; }

	[ObservableProperty]
	public partial bool CanSetUp { get; set; }

	[ObservableProperty]
	public partial bool CanRepatch { get; set; }

	[ObservableProperty]
	public partial bool CanRepair { get; set; }

	// Repair is the main action only when the loader is damaged, and an ordinary option otherwise.
	[ObservableProperty]
	public partial bool IsRepairPrimary { get; set; }

	[ObservableProperty]
	public partial bool CanUpdateLoader { get; set; }

	[ObservableProperty]
	public partial bool CanRemove { get; set; }

	private bool CanStart => !_operations.IsRunning;

	[RelayCommand(CanExecute = nameof(CanStart))]
	private async Task RefreshAsync()
	{
		try
		{
			SetupStatus status = await Task.Run(() => _setup.GetStatusAsync());

			ApplyStatus(status);
		}
		catch (Exception ex)
		{
			ApplyFailure(ex);

			return;
		}

		await CheckLoaderUpdateAsync();
	}

	[RelayCommand(CanExecute = nameof(CanStart))]
	private async Task SetUpAsync()
	{
		await RunAsync("Setting up the mod loader", "Mod loader set up", (progress, cancellationToken) => _setup.SetUpAsync(progress, cancellationToken));
	}

	[RelayCommand(CanExecute = nameof(CanStart))]
	private async Task RepatchAsync()
	{
		await RunAsync("Patching the game", "Game patched", (progress, cancellationToken) => _setup.RepatchAsync(progress, cancellationToken));
	}

	[RelayCommand(CanExecute = nameof(CanStart))]
	private async Task RepairAsync()
	{
		await RunAsync("Repairing the mod loader", "Mod loader repaired", (progress, cancellationToken) => _setup.RepairAsync(progress, cancellationToken));
	}

	// Setting up again is also how the loader is updated, because it installs whatever release the backend has marked active.
	[RelayCommand(CanExecute = nameof(CanStart))]
	private async Task UpdateLoaderAsync()
	{
		await RunAsync("Updating the mod loader", "Mod loader updated", (progress, cancellationToken) => _setup.SetUpAsync(progress, cancellationToken));
	}

	[RelayCommand(CanExecute = nameof(CanStart))]
	private async Task RemoveAsync()
	{
		DialogRequest request = new()
		{
			Title = "Remove the mod loader?",
			Message = "This will remove the mod loader from the game. Your installed mods stay where they are, but they will not load until the loader is set up again.",
			Buttons = [new DialogButtonSpec("Remove loader", DialogButtonKind.Danger), new DialogButtonSpec("Cancel", DialogButtonKind.Primary)],
			CancelIndex = 1,
		};

		DialogOutcome outcome = await _dialogs.ShowAsync(request, CancellationToken.None);

		if (outcome.ButtonIndex != 0)
		{
			return;
		}

		await RunAsync("Removing the mod loader", "Mod loader removed", (progress, cancellationToken) => _setup.RemoveAsync(progress, cancellationToken));
	}

	private async Task RunAsync(string runningText, string finishedText, Func<IProgress<OperationProgress>, CancellationToken, Task> work)
	{
		await _operations.RunAsync(runningText, finishedText, work);

		// Refreshed whatever happened, because a failure part way through can still have changed the game.
		await RefreshAsync();
	}

	private async Task CheckLoaderUpdateAsync()
	{
		LoaderUpdateText = string.Empty;
		CanUpdateLoader = false;

		if (!_loaderInstalled)
		{
			return;
		}

		try
		{
			bool available = await _setup.IsLoaderUpdateAvailableAsync();

			CanUpdateLoader = available;
			LoaderUpdateText = available ? "An update is available." : "Up to date.";
		}
		catch (Exception ex) when (ex is HttpRequestException or WorkshopApiException or OperationCanceledException)
		{
			// Being offline is ordinary, and only the update check is lost, so it is not worth an error dialog.
			LoaderUpdateText = "Could not check for updates.";
		}
	}

	private void ApplyStatus(SetupStatus status)
	{
		_loaderInstalled = status.LoaderInstalled;
		GameFolder = status.Game?.InstallDirectory ?? "Not found";
		Branch = status.Game?.VersionName ?? "Unknown";
		LoaderText = status.LoaderInstalled ? "Installed" : "Not installed";

		Problems = status.LoaderProblems
			.Select(problem => $"{problem.Path} is {(problem.Kind == LoaderFileProblemKind.Missing ? "missing" : "changed")} ({(problem.Root == LoaderRoot.Mods ? "mods" : status.Game?.Engine == GameEngine.Godot ? "loader" : "game")} folder)")
			.ToList();
		HasProblems = Problems.Count > 0;

		CanSetUp = status.State == SetupState.NotSetUp;
		CanRepatch = status.State == SetupState.NeedsRepatch;
		CanRepair = status.State is SetupState.Ready or SetupState.NeedsRepatch or SetupState.LoaderIncomplete;
		IsRepairPrimary = status.State == SetupState.LoaderIncomplete;
		CanRemove = status.State is SetupState.Ready or SetupState.NeedsRepatch or SetupState.LoaderIncomplete;

		(string label, string message, bool good, bool warning, bool bad) = Describe(status.State);

		StatusLabel = label;
		Message = message;
		IsGood = good;
		IsWarning = warning;
		IsBad = bad;
	}

	private void ApplyFailure(Exception exception)
	{
		FailureInfo failure = FailureClassifier.Classify(exception);

		_loaderInstalled = false;
		StatusLabel = "Could not check";
		Message = failure.Message;
		IsGood = false;
		IsWarning = false;
		IsBad = true;
		CanSetUp = false;
		CanRepatch = false;
		CanRepair = false;
		IsRepairPrimary = false;
		CanUpdateLoader = false;
		CanRemove = false;
	}

	private static (string Label, string Message, bool Good, bool Warning, bool Bad) Describe(SetupState state)
	{
		return state switch
		{
			SetupState.Ready => ("Ready", "The mod loader is installed and the game is patched.", true, false, false),
			SetupState.NotSetUp => ("Not installed", "The mod loader is not installed in the game yet.", false, true, false),
			SetupState.NeedsRepatch => ("Needs patching", "The game was updated and needs patching again.", false, true, false),
			SetupState.LoaderIncomplete => ("Loader damaged", "Some mod loader files are missing or have been changed, so the game may not start.", false, true, false),
			SetupState.UnsupportedBranch => ("Unsupported branch", "Only the Unity stable branch is supported. Switch to stable in Steam, then check again.", false, false, true),
			SetupState.IncompatibleGame => ("Incompatible game", "The game has probably been updated, and this client needs an update too.", false, false, true),
			_ => ("Game not found", "Could not find The Long Drive in any Steam library.", false, false, true),
		};
	}
}
