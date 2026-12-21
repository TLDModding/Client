using System.CommandLine;
using Microsoft.Extensions.DependencyInjection;
using TLDWorkshop.Core.Game;
using TLDWorkshop.Core.Install;
using TLDWorkshop.Core.Setup;

namespace TLDWorkshop.Cli;

internal static class GameCommands
{
	public static Command Create()
	{
		Command game = new("game", "Sets up, repairs and removes the mod loader in the game.");

		game.Subcommands.Add(Status());
		game.Subcommands.Add(Operation("setup", "Installs or updates the loader, then patches the game.", (setup, progress, token) => setup.SetUpAsync(progress, token)));
		game.Subcommands.Add(Operation("repair", "Like setup, and also re-checks the loader files against their recorded hashes.", (setup, progress, token) => setup.RepairAsync(progress, token)));
		game.Subcommands.Add(Repatch());
		game.Subcommands.Add(Operation("remove", "Unpatches the game, then removes the loader files. Installed mods are left alone.", (setup, progress, token) => setup.RemoveAsync(progress, token)));

		return game;
	}

	private static Command Status()
	{
		Option<bool> verbose = new("--verbose", "-v") { Description = "Also show what the patch targets look like." };
		Option<bool> checkUpdates = new("--check-updates") { Description = "Also ask the backend whether a newer loader release is available." };
		Option<bool> json = CliOptions.Json();

		Command command = new("status", "Shows whether the game is set up. This does not use the network unless --check-updates is given.");
		command.Options.Add(verbose);
		command.Options.Add(checkUpdates);
		command.Options.Add(json);

		command.SetAction((parseResult, cancellationToken) => CliRunner.RunAsync(
			new PromptPolicy(),
			cancellationToken,
			async services =>
			{
				ISetupService setup = services.GetRequiredService<ISetupService>();
				SetupStatus status = await setup.GetStatusAsync(cancellationToken);
				bool? updateAvailable = null;

				if (parseResult.GetValue(checkUpdates))
				{
					updateAvailable = await setup.IsLoaderUpdateAvailableAsync(cancellationToken);
				}

				if (parseResult.GetValue(json))
				{
					JsonOutput.Write(new { status, loaderUpdateAvailable = updateAvailable });
				}
				else
				{
					Print(status, parseResult.GetValue(verbose));

					if (updateAvailable is not null)
					{
						Console.WriteLine($"Update:  {(updateAvailable == true ? "a newer loader release is available" : "the loader matches the backend")}");
					}
				}

				return status.State == SetupState.GameNotFound ? 1 : 0;
			}));

		return command;
	}

	private static Command Repatch()
	{
		Option<bool> auto = new("--auto") { Description = "Only act if the autoRepatch setting is on and a game update has undone the patch." };
		Option<bool> yes = CliOptions.Yes();

		Command command = new("repatch", "Patches the game and touches nothing else, for example after a game update.");
		command.Options.Add(auto);
		command.Options.Add(yes);

		command.SetAction((parseResult, cancellationToken) => CliRunner.RunAsync(
			new PromptPolicy { AssumeYes = parseResult.GetValue(yes) },
			cancellationToken,
			async services =>
			{
				ISetupService setup = services.GetRequiredService<ISetupService>();
				ConsoleProgress progress = new();

				SetupStatus status = parseResult.GetValue(auto)
					? await setup.ApplyAutoRepatchAsync(progress, cancellationToken)
					: await setup.RepatchAsync(progress, cancellationToken);

				Print(status, verbose: false);
				return 0;
			}));

		return command;
	}

	private static Command Operation(string name, string description, Func<ISetupService, IProgress<OperationProgress>, CancellationToken, Task<SetupStatus>> run)
	{
		Option<bool> yes = CliOptions.Yes();
		Option<bool> overwrite = CliOptions.Overwrite();

		Command command = new(name, description);
		command.Options.Add(yes);
		command.Options.Add(overwrite);

		command.SetAction((parseResult, cancellationToken) => CliRunner.RunAsync(
			new PromptPolicy { AssumeYes = parseResult.GetValue(yes), Overwrite = parseResult.GetValue(overwrite) },
			cancellationToken,
			async services =>
			{
				SetupStatus status = await run(services.GetRequiredService<ISetupService>(), new ConsoleProgress(), cancellationToken);

				Print(status, verbose: false);
				return 0;
			}));

		return command;
	}

	private static void Print(SetupStatus status, bool verbose)
	{
		if (status.Game is null)
		{
			Console.WriteLine($"State:   {status.State}");
			Console.Error.WriteLine("Could not find The Long Drive in any Steam library.");
			return;
		}

		string build = status.Game.BuildId is null ? string.Empty : $" (build {status.Game.BuildId})";

		Console.WriteLine($"Game:    {status.Game.InstallDirectory}");
		Console.WriteLine($"Branch:  {status.Game.Branch.DisplayName()}{build}");
		Console.WriteLine($"Loader:  {(status.LoaderInstalled ? "Installed" : "Not installed")}, {(status.Patch?.LoaderPresent == true ? "TLDLoader.dll present" : "TLDLoader.dll missing")}");

		foreach (LoaderFileProblem problem in status.LoaderProblems)
		{
			Console.WriteLine($"  {problem.Kind}: {problem.Path} ({problem.Root})");
		}

		Console.WriteLine($"Patch:   {status.Patch?.State}");

		if (status.LastPatch is not null)
		{
			string patchedBuild = status.LastPatch.BuildId is null ? string.Empty : $" on build {status.LastPatch.BuildId}";

			Console.WriteLine($"Patched by this client: {status.LastPatch.PatchedAt.LocalDateTime}{patchedBuild}");
		}

		Console.WriteLine($"State:   {status.State}");

		if (verbose && status.Patch is not null)
		{
			PrintTargets(status.Patch);
		}
	}

	private static void PrintTargets(PatchReport report)
	{
		foreach (PatchTargetReport target in report.Targets)
		{
			string outcome = !target.MethodFound ? "method not found" : target.IsPatched ? "patched" : "not patched";

			Console.WriteLine($"  {target.Target.TypeName}.{target.Target.MethodName} -> {target.Target.LoaderMethodName} ({target.Target.Position}): {outcome}");

			if (!target.MethodFound)
			{
				continue;
			}

			Console.WriteLine($"    {target.InstructionCount} instructions, {target.ReturnCount} return(s), {target.BranchesToFinalInstruction} branch(es) to the final instruction");

			foreach (string line in target.Preview)
			{
				Console.WriteLine($"      {line}");
			}
		}
	}
}
