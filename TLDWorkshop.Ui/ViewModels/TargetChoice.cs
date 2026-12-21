namespace TLDWorkshop.Ui.ViewModels;

// One entry of the game version picker. The name is what is shown, the key is what the workshop is asked for.
public sealed record TargetChoice(string Key, string Name)
{
	public override string ToString() => Name;
}
