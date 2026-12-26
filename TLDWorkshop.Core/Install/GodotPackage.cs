using System.IO.Compression;
using System.Text.Json;

namespace TLDWorkshop.Core.Install;

internal static class GodotPackage
{
	// What the game puts in front of the path of each of its own files.
	public const string ResourcePrefix = "res://";

	private const string ModsFolder = "mods-unpacked/";

	// A mod for the Godot game. The loader reads these straight from the zip, so they are installed without being unpacked.
	public static bool Is(IEnumerable<string> paths)
	{
		return paths.Any(path => path.StartsWith(ModsFolder, StringComparison.Ordinal));
	}

	// The right folder, but inside another one, where the loader would not find it.
	public static bool IsWrapped(IEnumerable<string> paths)
	{
		return paths.Any(path => path.Contains("/" + ModsFolder, StringComparison.Ordinal));
	}

	public static bool IsZip(string path) => path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);

	// The mod's own folder inside the zip, which the loader knows it by. Null if there isn't exactly one.
	public static string? FindId(IEnumerable<string> paths)
	{
		List<string> ids = paths
			.Where(path => path.StartsWith(ModsFolder, StringComparison.Ordinal))
			.Select(path => path[ModsFolder.Length..])
			.Where(path => path.IndexOf('/') > 0)
			.Select(path => path[..path.IndexOf('/')])
			.Distinct(StringComparer.Ordinal)
			.Take(2)
			.ToList();

		return ids.Count == 1 ? ids[0] : null;
	}

	// What a zip in the Mods folder says about itself, or null if it is not a Godot mod or cannot be read.
	public static GodotModInfo? ReadInfo(string zipPath)
	{
		try
		{
			using ZipArchive archive = ZipFile.OpenRead(zipPath);

			if (FindId(archive.Entries.Select(entry => entry.FullName)) is not string id)
			{
				return null;
			}

			GodotModInfo info = new() { Id = id };

			if (archive.GetEntry($"{ModsFolder}{id}/manifest.json") is not ZipArchiveEntry manifest)
			{
				return info;
			}

			try
			{
				using Stream stream = manifest.Open();
				using JsonDocument document = JsonDocument.Parse(stream);
				JsonElement root = document.RootElement;

				string? authors = TryGet(root, "extra", out JsonElement extra) && TryGet(extra, "godot", out JsonElement godot)
					&& TryGet(godot, "authors", out JsonElement list) && list.ValueKind == JsonValueKind.Array
					? string.Join(", ", list.EnumerateArray().Where(author => author.ValueKind == JsonValueKind.String).Select(author => author.GetString()))
					: null;

				return info with { Name = Text(root, "name"), Version = Text(root, "version_number"), Author = string.IsNullOrWhiteSpace(authors) ? null : authors };
			}
			catch (JsonException)
			{
				// Still a mod, and the loader will say what is wrong with it.
				return info;
			}
		}
		catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
		{
			// It may still be being copied in, and one bad file must not hide the others.
			return null;
		}
	}

	private static string? Text(JsonElement parent, string name)
	{
		return TryGet(parent, name, out JsonElement value) && value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString()) ? value.GetString()!.Trim() : null;
	}

	// The game scripts a mod says it hooks, in extra.godot.hooked_scripts of its manifest.json.
	public static IReadOnlyList<string> ReadHookedScripts(string zipPath)
	{
		using ZipArchive archive = ZipFile.OpenRead(zipPath);

		ZipArchiveEntry? manifest = archive.Entries.FirstOrDefault(entry =>
			entry.Name == "manifest.json" && entry.FullName.StartsWith(ModsFolder, StringComparison.Ordinal) && entry.FullName.Count(c => c == '/') == 2);

		if (manifest is null)
		{
			return [];
		}

		try
		{
			using Stream stream = manifest.Open();
			using JsonDocument document = JsonDocument.Parse(stream);

			if (!TryGet(document.RootElement, "extra", out JsonElement extra)
				|| !TryGet(extra, "godot", out JsonElement godot)
				|| !TryGet(godot, "hooked_scripts", out JsonElement scripts))
			{
				return [];
			}

			if (scripts.ValueKind != JsonValueKind.Array || scripts.EnumerateArray().Any(script => script.ValueKind != JsonValueKind.String))
			{
				throw new InvalidDataException("The mod's manifest.json has a hooked_scripts that is not a list of script paths.");
			}

			return scripts.EnumerateArray().Select(script => script.GetString()!).ToList();
		}
		catch (JsonException ex)
		{
			throw new InvalidDataException("The mod's manifest.json could not be read.", ex);
		}
	}

	private static bool TryGet(JsonElement parent, string name, out JsonElement value)
	{
		value = default;

		return parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out value);
	}
}

internal sealed record GodotModInfo
{
	// The name of the mod's folder, such as Author-ModName.
	public required string Id { get; init; }

	public string? Name { get; init; }

	public string? Author { get; init; }

	public string? Version { get; init; }
}
