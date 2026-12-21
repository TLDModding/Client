using TLDWorkshop.Core.Game;

namespace TLDWorkshop.Core.Api;

// The target of the game as installed now. Looked up again after a few seconds, so switching branch in Steam
// is noticed without restarting the client, without reading Steam's files for every request.
public sealed class GameTargetProvider : ITargetProvider
{
	private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(5);

	private readonly IGameLocator _locator;
	private readonly object _gate = new();

	private string? _cached;
	private DateTime _cachedAt;

	public GameTargetProvider(IGameLocator locator)
	{
		_locator = locator;
	}

	public string Current
	{
		get
		{
			lock (_gate)
			{
				if (_cached is null || DateTime.UtcNow - _cachedAt > Lifetime)
				{
					// With no game found there is nothing to go on, and the only game version there has been is Unity stable.
					_cached = _locator.Locate()?.TargetKey ?? GameTargets.UnityStable;
					_cachedAt = DateTime.UtcNow;
				}

				return _cached;
			}
		}
	}
}
