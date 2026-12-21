using System.CommandLine;
using Microsoft.Extensions.DependencyInjection;
using TLDWorkshop.Core.Api;
using TLDWorkshop.Core.Discovery;
using TLDWorkshop.Core.Install;
using TLDWorkshop.Core.Models;

namespace TLDWorkshop.Cli;

internal static class ModCommands
{
	public static IEnumerable<Command> Create()
	{
		yield return InstallMod();
		yield return UninstallMod();
		yield return ListMods();
		yield return Installed();
		yield return Info();
		yield return Versions();
	}

	private static Command InstallMod()
	{
		Argument<string> slug = new("slug") { Description = "The mod's slug." };
		Argument<string?> version = new("version") { Description = "A specific version. The current version is used when this is left out.", Arity = ArgumentArity.ZeroOrOne };
		Option<bool> yes = CliOptions.Yes();
		Option<bool> overwrite = CliOptions.Overwrite();
		Option<bool> update = new("--update") { Description = "Update the mod, keeping whether it was installed only as a dependency. The mod loader uses this, because an update is not the user asking for the mod." };

		Command command = new("install", "Installs a mod, and any dependencies it needs.");
		command.Arguments.Add(slug);
		command.Arguments.Add(version);
		command.Options.Add(yes);
		command.Options.Add(overwrite);
		command.Options.Add(update);

		command.SetAction((parseResult, cancellationToken) => CliRunner.RunAsync(
			new PromptPolicy { AssumeYes = parseResult.GetValue(yes), Overwrite = parseResult.GetValue(overwrite) },
			cancellationToken,
			async services =>
			{
				await Inventory.LoadAsync(services, cancellationToken);

				IModInstaller installer = services.GetRequiredService<IModInstaller>();
				InstallResult result = parseResult.GetValue(update)
						? await installer.UpdateAsync(parseResult.GetValue(slug)!, parseResult.GetValue(version), new ConsoleProgress(), cancellationToken)
						: await installer.InstallAsync(parseResult.GetValue(slug)!, parseResult.GetValue(version), new ConsoleProgress(), cancellationToken);

				foreach (InstalledMod dependency in result.Dependencies)
				{
					Console.WriteLine($"Installed dependency {dependency.Slug} {dependency.Version}.");
				}

				Console.WriteLine($"Installed {result.Mod.Slug} {result.Mod.Version}.");
				return 0;
			}));

		return command;
	}

	private static Command UninstallMod()
	{
		Argument<string> slug = new("slug") { Description = "The mod's slug." };
		Option<bool> force = CliOptions.Force();

		Command command = new("uninstall", "Removes an installed mod.");
		command.Arguments.Add(slug);
		command.Options.Add(force);

		command.SetAction((parseResult, cancellationToken) => CliRunner.RunAsync(
			new PromptPolicy { Force = parseResult.GetValue(force) },
			cancellationToken,
			async services =>
			{
				await Inventory.LoadAsync(services, cancellationToken);

				string target = parseResult.GetValue(slug)!;
				bool removed = await services.GetRequiredService<IModInstaller>().UninstallAsync(target, cancellationToken);

				Console.WriteLine(removed ? $"Uninstalled {target}." : $"{target} is not installed.");
				return removed ? 0 : 1;
			}));

		return command;
	}

	private static Command ListMods()
	{
		Option<bool> json = CliOptions.Json();

		Command command = new("list", "Lists the mods available on the workshop.");
		command.Options.Add(json);

		command.SetAction((parseResult, cancellationToken) => CliRunner.RunAsync(
			new PromptPolicy(),
			cancellationToken,
			async services =>
			{
				ManifestDto manifest = await services.GetRequiredService<IWorkshopApiClient>().GetManifestAsync(cancellationToken: cancellationToken);

				if (parseResult.GetValue(json))
				{
					JsonOutput.Write(manifest.Mods);
					return 0;
				}

				ConsoleTable.Write(manifest.Mods
					.Select(mod => new[] { mod.Slug, mod.Name, $"{mod.Version.Version} ({mod.Version.Type})" })
					.ToList());

				Console.WriteLine($"{manifest.Mods.Count} mods.");
				return 0;
			}));

		return command;
	}

	private static Command Installed()
	{
		Option<bool> json = CliOptions.Json();

		Command command = new("installed", "Lists the mods installed, including any in the Mods folder that this client did not install.");
		command.Options.Add(json);

		command.SetAction((parseResult, cancellationToken) => CliRunner.RunAsync(
			new PromptPolicy(),
			cancellationToken,
			async services =>
			{
				(ModInventoryResult inventory, bool workshopReached) = await Inventory.LoadAsync(services, cancellationToken);

				// Warnings go to the error stream, so they never end up inside the JSON.
				if (!workshopReached)
				{
					Console.Error.WriteLine("Could not reach the workshop, so mods in the folder have not been matched.");
				}

				if (inventory.FolderUnreadable)
				{
					Console.Error.WriteLine("Could not read the Mods folder, so mods installed some other way are not shown.");
				}

				if (parseResult.GetValue(json))
				{
					JsonOutput.Write(new
					{
						inventory.Installed,
						Found = inventory.Found.Select(mod => new
						{
							mod.FileName,
							mod.Name,
							mod.Author,
							mod.Version,
							Match = workshopReached ? mod.Match : (DetectedModMatch?)null,
							mod.Listing?.Slug,
							WorkshopVersion = mod.Listing?.Version.Version,
						}),
					});
					return 0;
				}

				ConsoleTable.Write(inventory.Installed
					.Select(mod => new[]
					{
						mod.Slug,
						mod.Version,
						mod.PackageType.ToString(),
						mod.InstalledAt.LocalDateTime.ToString(),
						(mod.Name ?? string.Empty) + (mod.IsDependency ? "  (dependency)" : string.Empty),
					})
					.ToList());

				Console.WriteLine($"{inventory.Installed.Count} installed.");

				if (inventory.Found.Count == 0)
				{
					return 0;
				}

				Console.WriteLine();
				Console.WriteLine("Found in your Mods folder, installed some other way:");

				ConsoleTable.Write(inventory.Found
					.Select(mod => new[] { mod.FileName, mod.Version ?? "?", workshopReached ? Describe(mod) : string.Empty })
					.ToList());

				Console.WriteLine($"{inventory.Found.Count} found.");
				return 0;
			}));

		return command;
	}

	// The slug is given where there is one, because it is what 'install' takes to replace the file with the workshop's.
	private static string Describe(DetectedMod mod)
	{
		if (mod.Listing is null)
		{
			return "not in the workshop";
		}

		string comparison = mod.Match == DetectedModMatch.Identical
			? "matches the workshop"
			: $"differs from workshop version {mod.Listing.Version.Version}";

		return $"{comparison} ({mod.Listing.Slug})";
	}

	private static Command Info()
	{
		Argument<string> slug = new("slug") { Description = "The mod's slug." };
		Option<bool> json = CliOptions.Json();

		Command command = new("info", "Shows the details of a mod.");
		command.Arguments.Add(slug);
		command.Options.Add(json);

		command.SetAction((parseResult, cancellationToken) => CliRunner.RunAsync(
			new PromptPolicy(),
			cancellationToken,
			async services =>
			{
				string target = parseResult.GetValue(slug)!;
				ModDetailsDto mod = await services.GetRequiredService<IWorkshopApiClient>().GetModAsync(target, cancellationToken)
					?? throw new ModNotFoundException(target, null);

				if (parseResult.GetValue(json))
				{
					JsonOutput.Write(mod);
					return 0;
				}

				Console.WriteLine($"{mod.Name} ({mod.Slug})");
				Console.WriteLine($"Authors:      {string.Join(", ", mod.Authors)}");
				Console.WriteLine($"Category:     {mod.Category ?? "none"}");
				Console.WriteLine($"Version:      {mod.Version.Version} ({mod.Version.Type}, {mod.Version.Date}), {mod.VersionCount} total");
				Console.WriteLine($"File:         {mod.Version.File.Name} [{mod.Version.File.PackageType}] {mod.Version.File.Size} bytes");
				Console.WriteLine($"Dependencies: {(mod.Dependencies.Count == 0 ? "none" : string.Join(", ", mod.Dependencies.Select(dependency => dependency.Slug)))}");
				Console.WriteLine(mod.Description);
				return 0;
			}));

		return command;
	}

	private static Command Versions()
	{
		Argument<string> slug = new("slug") { Description = "The mod's slug." };
		Option<bool> json = CliOptions.Json();

		Command command = new("versions", "Lists every version of a mod.");
		command.Arguments.Add(slug);
		command.Options.Add(json);

		command.SetAction((parseResult, cancellationToken) => CliRunner.RunAsync(
			new PromptPolicy(),
			cancellationToken,
			async services =>
			{
				string target = parseResult.GetValue(slug)!;
				ModVersionsDto versions = await services.GetRequiredService<IWorkshopApiClient>().GetModVersionsAsync(target, cancellationToken: cancellationToken)
					?? throw new ModNotFoundException(target, null);

				if (parseResult.GetValue(json))
				{
					JsonOutput.Write(versions);
					return 0;
				}

				foreach (VersionDto version in versions.Versions)
				{
					string marker = version.Version == versions.RecommendedVersion ? " *" : string.Empty;

					Console.WriteLine($"{version.Version,-12} {version.Type,-6} {version.Date}{marker}");
				}

				return 0;
			}));

		return command;
	}
}
