namespace TLDWorkshop.Core.Install;

public sealed class HookSourcesException : Exception
{
	public HookSourcesException(string message, Exception? innerException = null)
		: base(message, innerException)
	{
	}
}
