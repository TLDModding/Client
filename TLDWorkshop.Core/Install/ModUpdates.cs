using TLDWorkshop.Core.Models;

namespace TLDWorkshop.Core.Install;

// Version is what to pass to the installer, null for the recommended release, so the server's latest one is what gets installed.
public sealed record ModUpdate(string? Version, string VersionText);

// Which track a mod is on comes from what the workshop says about the installed version, never from how it is numbered.
public static class ModUpdates
{
	// Null if there is nothing to offer.
	public static ModUpdate? Find(string installed, ManifestModDto listing)
	{
		bool isRecommended = Same(installed, listing.Version.Version);
		ModUpdate? recommended = isRecommended ? null : new ModUpdate(null, listing.Version.Version);
		int beta = IndexOfBeta(installed, listing);

		// Not a beta, so any difference counts, and a mod installed at an older version on purpose is offered the current one too.
		if (beta < 0)
		{
			return recommended;
		}

		// Someone on a beta moves forward only, to whichever of the newest beta and the recommended release was uploaded last.
		BetaVersionDto newest = listing.Betas[0];

		if (!newest.NewerThanRecommended)
		{
			return recommended;
		}

		return beta == 0 ? null : new ModUpdate(newest.Version, newest.Version);
	}

	// True when a beta is installed and going back to the recommended release is not already what Find offers.
	public static bool CanReturnToRecommended(string installed, ManifestModDto listing)
	{
		return IndexOfBeta(installed, listing) >= 0
			&& !Same(installed, listing.Version.Version)
			&& Find(installed, listing) is not { Version: null };
	}

	private static int IndexOfBeta(string installed, ManifestModDto listing)
	{
		for (int index = 0; index < listing.Betas.Count; index++)
		{
			if (Same(installed, listing.Betas[index].Version))
			{
				return index;
			}
		}

		return -1;
	}

	private static bool Same(string first, string second) => string.Equals(first, second, StringComparison.OrdinalIgnoreCase);
}
