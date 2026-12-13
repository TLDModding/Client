namespace TLDWorkshop.Core.Api;

// The backend address is deliberately not a user setting, because the client installs whatever the backend serves into the game.
public static class BackendDefaults
{
	public const string DefaultUrl = "https://tldworkshop.com/";

	public const string UrlOverrideVariable = "TLD_WORKSHOP_URL";

	public static Uri Resolve()
	{
		string? overridden = Environment.GetEnvironmentVariable(UrlOverrideVariable);

		// A value that is not a web address is ignored rather than trusted, so a typo can never send requests somewhere unintended.
		if (Uri.TryCreate(overridden, UriKind.Absolute, out Uri? uri) && uri.Scheme is "https" or "http")
		{
			return uri;
		}

		return new Uri(DefaultUrl);
	}
}
