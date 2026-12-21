namespace TLDWorkshop.Core.Api;

// Which game version the workshop should be asked about. Always an explicit key and never "whatever the
// server's default is", because that default will move when the game does and older answers would be wrong.
public interface ITargetProvider
{
	string Current { get; }
}
