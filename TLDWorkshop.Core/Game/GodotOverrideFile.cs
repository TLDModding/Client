using System.Text;

namespace TLDWorkshop.Core.Game;

// Edits the settings file the Godot game reads at start-up. The game keeps its own graphics settings in it, so only the
// loader's lines are ever touched, and it is edited as text so that everything else stays exactly as it was.
internal static class GodotOverrideFile
{
	private const string Section = "[autoload_prepend]";

	// Godot runs these from the bottom up, before the game's own. The bootstrap has to be first, because it mounts the zip the others are in.
	private static readonly (string Key, string Value)[] Entries =
	[
		("ModLoader", "\"*res://addons/mod_loader/mod_loader.gd\""),
		("ModLoaderStore", "\"*res://addons/mod_loader/mod_loader_store.gd\""),
		("ModLoaderMod", "\"*res://addons/mod_loader/api/mod.gd\""),
		("TldBootstrap", "\"*user://modloader/bootstrap.gd\""),
	];

	public static PatchState Read(string text)
	{
		List<string> found = Split(text).Lines
			.Where(line => line.InSection && EntryIndex(line.Text) >= 0)
			.Select(line => Normalise(line.Text))
			.ToList();

		if (found.Count == 0)
		{
			return PatchState.Unpatched;
		}

		// The order matters as much as the lines do.
		return found.SequenceEqual(Entries.Select(entry => $"{entry.Key}={entry.Value}")) ? PatchState.Patched : PatchState.PartiallyPatched;
	}

	public static string Add(string text)
	{
		(List<Line> lines, string newLine) = Split(Remove(text));
		List<string> result = lines.Select(line => line.Text).ToList();
		IEnumerable<string> entries = Entries.Select(entry => $"{entry.Key}={entry.Value}");

		int last = lines.FindLastIndex(line => line.InSection);

		if (last < 0)
		{
			TrimEnd(result);

			if (result.Count > 0)
			{
				result.Add(string.Empty);
			}

			result.Add(Section);
			result.Add(string.Empty);
			result.AddRange(entries);
		}
		else
		{
			// After whatever another tool has put there, but before the blank lines that separate the next section.
			while (string.IsNullOrWhiteSpace(result[last]))
			{
				last--;
			}

			result.InsertRange(last + 1, IsHeader(result[last]) ? entries.Prepend(string.Empty) : entries);
		}

		return Join(result, newLine);
	}

	public static string Remove(string text)
	{
		(List<Line> lines, string newLine) = Split(text);

		if (!lines.Any(line => line.InSection && EntryIndex(line.Text) >= 0))
		{
			return text;
		}

		lines.RemoveAll(line => line.InSection && EntryIndex(line.Text) >= 0);

		// A section left with nothing in it goes too, and one that still holds something else stays.
		if (lines.Where(line => line.InSection).All(line => string.IsNullOrWhiteSpace(line.Text) || IsHeader(line.Text)))
		{
			lines.RemoveAll(line => line.InSection);
		}

		return Join(lines.Select(line => line.Text).ToList(), newLine);
	}

	private static (List<Line> Lines, string NewLine) Split(string text)
	{
		List<Line> lines = new();
		bool inSection = false;

		foreach (string raw in text.Split('\n'))
		{
			string line = raw.TrimEnd('\r');

			if (IsHeader(line))
			{
				inSection = line.Trim() == Section;
			}

			lines.Add(new Line(line, inSection));
		}

		return (lines, text.Contains("\r\n") ? "\r\n" : "\n");
	}

	private static string Join(List<string> lines, string newLine)
	{
		TrimEnd(lines);

		return lines.Count == 0 ? string.Empty : new StringBuilder().AppendJoin(newLine, lines).Append(newLine).ToString();
	}

	private static void TrimEnd(List<string> lines)
	{
		while (lines.Count > 0 && string.IsNullOrWhiteSpace(lines[^1]))
		{
			lines.RemoveAt(lines.Count - 1);
		}
	}

	private static bool IsHeader(string line)
	{
		string trimmed = line.Trim();

		// A value may be a list spread over several lines, so only a plain name in brackets counts.
		return trimmed.Length > 2 && trimmed[0] == '[' && trimmed[^1] == ']' && trimmed[1..^1].All(c => char.IsLetterOrDigit(c) || c is '_' or '.' or '/' or '-');
	}

	private static int EntryIndex(string line)
	{
		int equals = line.IndexOf('=');

		return equals < 0 ? -1 : Array.FindIndex(Entries, entry => entry.Key == line[..equals].Trim());
	}

	private static string Normalise(string line)
	{
		int equals = line.IndexOf('=');

		return $"{line[..equals].Trim()}={line[(equals + 1)..].Trim()}";
	}

	private readonly record struct Line(string Text, bool InSection);
}
