namespace TLDWorkshop.Core.Install;

// Thrown before anything has been changed, because the mod belongs to a different game version than the one installed.
public sealed class WrongGameVersionException : Exception
{
	public WrongGameVersionException(string message)
		: base(message)
	{
	}
}
