using System.Diagnostics;
using System.IO.Compression;
using TLDWorkshop.Core.Api;
using TLDWorkshop.Core.Models;
using TLDWorkshop.Core.Settings;

namespace TLDWorkshop.Core.Install;

// GDRE Tools (MIT licence, github.com/GDRETools/gdsdecomp), which turns the Godot game's compiled scripts back into source.
// Only downloaded once a mod needs it, because it is far bigger than the client and most players may never use it.
public sealed class GdreTool
{
	private const string Version = "2.7.4";

	private static readonly TimeSpan TimeLimit = TimeSpan.FromMinutes(5);

	// The hash is pinned, so nothing but the release this was tested with is ever run.
	private static readonly FileDto Package = new()
	{
		Url = $"https://github.com/GDRETools/gdsdecomp/releases/download/v{Version}/GDRE_tools-v{Version}-windows.zip",
		Name = $"GDRE_tools-v{Version}-windows.zip",
		PackageType = PackageType.Zip,
		Size = 42626001,
		Sha256 = "af24c563eee501effb194d83595de64696c32547b2246034dbfb891a24bfa0ad",
	};

	private readonly IWorkshopApiClient _api;
	private readonly string _folder;

	public GdreTool(IWorkshopApiClient api, ClientPaths paths)
	{
		_api = api;
		_folder = Path.Combine(paths.ToolsFolder, "gdre-" + Version);
	}

	public async Task DecompileAsync(string gameExecutable, string outputFolder, IProgress<DownloadProgress>? progress, CancellationToken cancellationToken)
	{
		if (!OperatingSystem.IsWindows())
		{
			throw new HookSourcesException("Mods that hook the game's scripts can only be installed on Windows for now.");
		}

		string executable = await EnsureDownloadedAsync(progress, cancellationToken);

		ProcessStartInfo start = new(executable)
		{
			UseShellExecute = false,
			CreateNoWindow = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
		};
		start.ArgumentList.Add("--headless");
		start.ArgumentList.Add("--recover=" + gameExecutable);
		start.ArgumentList.Add("--scripts-only");
		start.ArgumentList.Add("--output=" + outputFolder);

		using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		limit.CancelAfter(TimeLimit);

		using Process process = Process.Start(start) ?? throw new HookSourcesException("Could not start the tool that reads the game's scripts.");

		try
		{
			// Its output has to be read even though it is not used, or it stops once the pipe is full.
			Task output = process.StandardOutput.ReadToEndAsync(limit.Token);
			Task errors = process.StandardError.ReadToEndAsync(limit.Token);

			await Task.WhenAll(output, errors, process.WaitForExitAsync(limit.Token));
		}
		catch (OperationCanceledException)
		{
			process.Kill(entireProcessTree: true);
			await process.WaitForExitAsync(CancellationToken.None);

			cancellationToken.ThrowIfCancellationRequested();

			throw new HookSourcesException("Reading the game's scripts took too long, so it was stopped.");
		}

		if (process.ExitCode != 0)
		{
			throw new HookSourcesException($"Could not read the game's scripts (GDRE Tools stopped with code {process.ExitCode}).");
		}
	}

	private async Task<string> EnsureDownloadedAsync(IProgress<DownloadProgress>? progress, CancellationToken cancellationToken)
	{
		string executable = Path.Combine(_folder, "gdre_tools.exe");

		if (File.Exists(executable))
		{
			return executable;
		}

		string workFolder = _folder + "-" + Guid.NewGuid().ToString("N");

		try
		{
			string zip = Path.Combine(workFolder, Package.Name);
			string unpacked = Path.Combine(workFolder, "unpacked");

			await _api.DownloadFileAsync(Package, zip, progress, cancellationToken);
			ZipFile.ExtractToDirectory(zip, unpacked);

			// Moved into place in one go, so the folder never exists half unpacked.
			Directory.Move(unpacked, _folder);
		}
		finally
		{
			if (Directory.Exists(workFolder))
			{
				Directory.Delete(workFolder, recursive: true);
			}
		}

		return executable;
	}
}
