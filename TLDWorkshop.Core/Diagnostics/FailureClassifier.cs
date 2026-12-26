using TLDWorkshop.Core.Api;
using TLDWorkshop.Core.Game;
using TLDWorkshop.Core.Install;
using TLDWorkshop.Core.Links;
using TLDWorkshop.Core.Setup;
using TLDWorkshop.Core.Updates;

namespace TLDWorkshop.Core.Diagnostics;

// The one place that decides what a failure means, so the CLI, the UI and the URL handler all describe it the same way.
public static class FailureClassifier
{
	public const int General = 1;
	public const int ApiError = 2;
	public const int VerificationFailed = 3;
	public const int BackendUnreachable = 4;
	public const int BadPackage = 5;
	public const int PartialInstall = 6;
	public const int PatchFailed = 7;
	public const int UnsupportedBranch = 8;
	public const int InvalidLink = 9;

	// The usual code for a process stopped with Ctrl+C.
	public const int Cancelled = 130;

	public static FailureInfo Classify(Exception exception)
	{
		return exception switch
		{
			SetupBlockedException blocked => Expected(BlockedCode(blocked.State), blocked.Message),
			SetupPartialException or PartialInstallException => Expected(PartialInstall, exception.Message),
			InstallCancelledException or UninstallCancelledException or SetupCancelledException => Expected(General, exception.Message),
			ModNotFoundException or DependencyResolutionException => Expected(General, exception.Message),
			WrongGameVersionException or HookSourcesException => Expected(General, exception.Message),
			InvalidLinkException => Expected(InvalidLink, exception.Message),
			LinkRelayException => Expected(General, exception.Message),
			GameRunningException => Expected(General, exception.Message),
			UpdateException => Expected(General, exception.Message),
			GameBranchNotSupportedException => Expected(UnsupportedBranch, exception.Message),
			GamePatchException patch => Expected(PatchFailed, DescribePatchFailure(patch)),
			WorkshopApiException => Expected(ApiError, $"API error: {exception.Message}"),
			DownloadVerificationException => Expected(VerificationFailed, $"Verification failed: {exception.Message}"),
			HttpRequestException => Expected(BackendUnreachable, $"Could not reach the workshop: {exception.Message}"),
			InvalidDataException => Expected(BadPackage, $"Bad package: {exception.Message}"),
			OperationCanceledException => Expected(Cancelled, "Cancelled."),
			IOException or UnauthorizedAccessException or BadImageFormatException => Expected(General, $"Could not read or write files: {exception.Message}"),
			_ => new FailureInfo { ExitCode = General, Message = exception.Message, IsExpected = false },
		};
	}

	private static int BlockedCode(SetupState state)
	{
		return state switch
		{
			SetupState.UnsupportedBranch => UnsupportedBranch,
			SetupState.IncompatibleGame => PatchFailed,
			_ => General,
		};
	}

	private static string DescribePatchFailure(GamePatchException exception)
	{
		return exception.InnerException is null ? exception.Message : $"{exception.Message} ({exception.InnerException.Message})";
	}

	private static FailureInfo Expected(int exitCode, string message)
	{
		return new FailureInfo { ExitCode = exitCode, Message = message };
	}
}
