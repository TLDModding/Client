using System.Globalization;
using Microsoft.Data.Sqlite;
using TLDWorkshop.Core.Game;
using TLDWorkshop.Core.Models;

namespace TLDWorkshop.Core.Install;

public sealed class SqliteInstallStore : IInstallStore
{
	private const int SchemaVersion = 5;

	private readonly string _connectionString;

	public SqliteInstallStore(string databasePath)
	{
		_connectionString = new SqliteConnectionStringBuilder
		{
			DataSource = databasePath,
			Mode = SqliteOpenMode.ReadWriteCreate,
			ForeignKeys = true,
		}.ToString();

		Initialize();
	}

	public IReadOnlyList<InstalledMod> GetInstalledMods()
	{
		using SqliteConnection connection = Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT slug, version, package_type, installed_at, is_dependency, name, thumbnail_url, thumbnail_sha256, target FROM installed_mods ORDER BY slug;";

		return ReadMods(command);
	}

	public InstalledMod? GetInstalledMod(string slug)
	{
		using SqliteConnection connection = Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT slug, version, package_type, installed_at, is_dependency, name, thumbnail_url, thumbnail_sha256, target FROM installed_mods WHERE slug = $slug;";
		command.Parameters.AddWithValue("$slug", slug);

		return ReadMods(command).FirstOrDefault();
	}

	public IReadOnlyList<InstalledFile> GetFiles(string slug)
	{
		using SqliteConnection connection = Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT path, mod_slug, sha256 FROM installed_files WHERE mod_slug = $slug ORDER BY path;";
		command.Parameters.AddWithValue("$slug", slug);

		return ReadFiles(command);
	}

	public IReadOnlyList<InstalledFile> GetOwners(string path)
	{
		using SqliteConnection connection = Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT path, mod_slug, sha256 FROM installed_files WHERE path = $path;";
		command.Parameters.AddWithValue("$path", path);

		return ReadFiles(command);
	}

	public IReadOnlyList<string> GetDependents(string slug)
	{
		using SqliteConnection connection = Open();
		using SqliteCommand command = connection.CreateCommand();

		// Rows only exist for installed mods because they are removed with the mod that owns them.
		command.CommandText = "SELECT mod_slug FROM mod_dependencies WHERE dependency_slug = $slug AND mod_slug <> $slug ORDER BY mod_slug;";
		command.Parameters.AddWithValue("$slug", slug);

		List<string> dependents = new();

		using SqliteDataReader reader = command.ExecuteReader();

		while (reader.Read())
		{
			dependents.Add(reader.GetString(0));
		}

		return dependents;
	}

	public void RecordInstall(InstalledMod mod, IReadOnlyList<InstalledFile> files, IReadOnlyList<string> dependencySlugs)
	{
		using SqliteConnection connection = Open();
		using SqliteTransaction transaction = connection.BeginTransaction();

		using (SqliteCommand upsert = connection.CreateCommand())
		{
			upsert.Transaction = transaction;
			upsert.CommandText = """
				INSERT INTO installed_mods (slug, version, package_type, installed_at, is_dependency, name, thumbnail_url, thumbnail_sha256, target)
				VALUES ($slug, $version, $packageType, $installedAt, $isDependency, $name, $thumbnailUrl, $thumbnailSha256, $target)
				ON CONFLICT(slug) DO UPDATE SET
					version = excluded.version,
					package_type = excluded.package_type,
					installed_at = excluded.installed_at,
					is_dependency = excluded.is_dependency,
					name = excluded.name,
					thumbnail_url = excluded.thumbnail_url,
					thumbnail_sha256 = excluded.thumbnail_sha256,
					target = excluded.target;
				""";
			upsert.Parameters.AddWithValue("$slug", mod.Slug);
			upsert.Parameters.AddWithValue("$version", mod.Version);
			upsert.Parameters.AddWithValue("$packageType", mod.PackageType.ToString());
			upsert.Parameters.AddWithValue("$installedAt", mod.InstalledAt.ToString("O", CultureInfo.InvariantCulture));
			upsert.Parameters.AddWithValue("$isDependency", mod.IsDependency ? 1 : 0);
			upsert.Parameters.AddWithValue("$name", (object?)mod.Name ?? DBNull.Value);
			upsert.Parameters.AddWithValue("$target", (object?)mod.Target ?? DBNull.Value);
			AddThumbnail(upsert, mod.Thumbnail);
			upsert.ExecuteNonQuery();
		}

		using (SqliteCommand clear = connection.CreateCommand())
		{
			clear.Transaction = transaction;
			clear.CommandText = "DELETE FROM installed_files WHERE mod_slug = $slug;";
			clear.Parameters.AddWithValue("$slug", mod.Slug);
			clear.ExecuteNonQuery();
		}

		foreach (InstalledFile file in files)
		{
			using SqliteCommand insert = connection.CreateCommand();
			insert.Transaction = transaction;
			insert.CommandText = "INSERT INTO installed_files (path, mod_slug, sha256) VALUES ($path, $slug, $sha256);";
			insert.Parameters.AddWithValue("$path", file.Path);
			insert.Parameters.AddWithValue("$slug", mod.Slug);
			insert.Parameters.AddWithValue("$sha256", file.Sha256);
			insert.ExecuteNonQuery();
		}

		using (SqliteCommand clearDependencies = connection.CreateCommand())
		{
			clearDependencies.Transaction = transaction;
			clearDependencies.CommandText = "DELETE FROM mod_dependencies WHERE mod_slug = $slug;";
			clearDependencies.Parameters.AddWithValue("$slug", mod.Slug);
			clearDependencies.ExecuteNonQuery();
		}

		foreach (string dependencySlug in dependencySlugs.Distinct(StringComparer.OrdinalIgnoreCase))
		{
			using SqliteCommand insert = connection.CreateCommand();
			insert.Transaction = transaction;
			insert.CommandText = "INSERT INTO mod_dependencies (mod_slug, dependency_slug) VALUES ($slug, $dependency);";
			insert.Parameters.AddWithValue("$slug", mod.Slug);
			insert.Parameters.AddWithValue("$dependency", dependencySlug);
			insert.ExecuteNonQuery();
		}

		transaction.Commit();
	}

	public void SetListing(string slug, string name, ThumbnailDto? thumbnail)
	{
		using SqliteConnection connection = Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "UPDATE installed_mods SET name = $name, thumbnail_url = $thumbnailUrl, thumbnail_sha256 = $thumbnailSha256 WHERE slug = $slug;";
		command.Parameters.AddWithValue("$slug", slug);
		command.Parameters.AddWithValue("$name", name);
		AddThumbnail(command, thumbnail);
		command.ExecuteNonQuery();
	}

	public void RemoveMod(string slug)
	{
		using SqliteConnection connection = Open();
		using SqliteCommand command = connection.CreateCommand();

		// The file rows go with it through ON DELETE CASCADE.
		command.CommandText = "DELETE FROM installed_mods WHERE slug = $slug;";
		command.Parameters.AddWithValue("$slug", slug);
		command.ExecuteNonQuery();
	}

	public PatchRecord? GetPatchRecord()
	{
		using SqliteConnection connection = Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT game_directory, branch, build_id, patched_at FROM game_patch WHERE id = 1;";

		using SqliteDataReader reader = command.ExecuteReader();

		if (!reader.Read())
		{
			return null;
		}

		return new PatchRecord
		{
			GameDirectory = reader.GetString(0),
			Branch = Enum.Parse<GameBranch>(reader.GetString(1)),
			BuildId = reader.IsDBNull(2) ? null : reader.GetString(2),
			PatchedAt = DateTimeOffset.Parse(reader.GetString(3), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
		};
	}

	public void RecordPatch(PatchRecord record)
	{
		using SqliteConnection connection = Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = """
			INSERT INTO game_patch (id, game_directory, branch, build_id, patched_at)
			VALUES (1, $gameDirectory, $branch, $buildId, $patchedAt)
			ON CONFLICT(id) DO UPDATE SET
				game_directory = excluded.game_directory,
				branch = excluded.branch,
				build_id = excluded.build_id,
				patched_at = excluded.patched_at;
			""";
		command.Parameters.AddWithValue("$gameDirectory", record.GameDirectory);
		command.Parameters.AddWithValue("$branch", record.Branch.ToString());
		command.Parameters.AddWithValue("$buildId", (object?)record.BuildId ?? DBNull.Value);
		command.Parameters.AddWithValue("$patchedAt", record.PatchedAt.ToString("O", CultureInfo.InvariantCulture));
		command.ExecuteNonQuery();
	}

	public void ClearPatchRecord()
	{
		using SqliteConnection connection = Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "DELETE FROM game_patch;";
		command.ExecuteNonQuery();
	}

	private static void AddThumbnail(SqliteCommand command, ThumbnailDto? thumbnail)
	{
		command.Parameters.AddWithValue("$thumbnailUrl", (object?)thumbnail?.Url ?? DBNull.Value);
		command.Parameters.AddWithValue("$thumbnailSha256", (object?)thumbnail?.Sha256 ?? DBNull.Value);
	}

	private static List<InstalledMod> ReadMods(SqliteCommand command)
	{
		List<InstalledMod> mods = new();

		using SqliteDataReader reader = command.ExecuteReader();

		while (reader.Read())
		{
			mods.Add(new InstalledMod
			{
				Slug = reader.GetString(0),
				Version = reader.GetString(1),
				PackageType = Enum.Parse<PackageType>(reader.GetString(2)),
				InstalledAt = DateTimeOffset.Parse(reader.GetString(3), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
				IsDependency = reader.GetInt64(4) != 0,
				Name = reader.IsDBNull(5) ? null : reader.GetString(5),
				Thumbnail = reader.IsDBNull(6) || reader.IsDBNull(7) ? null : new ThumbnailDto { Url = reader.GetString(6), Sha256 = reader.GetString(7) },
				Target = reader.IsDBNull(8) ? null : reader.GetString(8),
			});
		}

		return mods;
	}

	private static List<InstalledFile> ReadFiles(SqliteCommand command)
	{
		List<InstalledFile> files = new();

		using SqliteDataReader reader = command.ExecuteReader();

		while (reader.Read())
		{
			files.Add(new InstalledFile
			{
				Path = reader.GetString(0),
				ModSlug = reader.GetString(1),
				Sha256 = reader.GetString(2),
			});
		}

		return files;
	}

	private SqliteConnection Open()
	{
		SqliteConnection connection = new(_connectionString);
		connection.Open();

		return connection;
	}

	private void Initialize()
	{
		using SqliteConnection connection = Open();

		// Write-ahead logging lets one process read while another writes, which matters with the GUI and CLI both running.
		Execute(connection, "PRAGMA journal_mode = WAL;");

		using SqliteCommand versionCommand = connection.CreateCommand();
		versionCommand.CommandText = "PRAGMA user_version;";
		long currentVersion = (long)(versionCommand.ExecuteScalar() ?? 0L);

		if (currentVersion >= SchemaVersion)
		{
			return;
		}

		using SqliteTransaction transaction = connection.BeginTransaction();

		if (currentVersion < 1)
		{
			// Paths and slugs compare case-insensitively to match Windows file system behaviour.
			Execute(connection, transaction, """
				CREATE TABLE IF NOT EXISTS installed_mods (
					slug         TEXT PRIMARY KEY COLLATE NOCASE,
					version      TEXT NOT NULL,
					package_type TEXT NOT NULL,
					installed_at TEXT NOT NULL
				);
				""");

			Execute(connection, transaction, """
				CREATE TABLE IF NOT EXISTS installed_files (
					path     TEXT NOT NULL COLLATE NOCASE,
					mod_slug TEXT NOT NULL COLLATE NOCASE REFERENCES installed_mods(slug) ON DELETE CASCADE,
					sha256   TEXT NOT NULL,
					PRIMARY KEY (path, mod_slug)
				);
				""");

			Execute(connection, transaction, "CREATE INDEX IF NOT EXISTS ix_installed_files_mod ON installed_files(mod_slug);");
		}

		if (currentVersion < 2)
		{
			Execute(connection, transaction, "ALTER TABLE installed_mods ADD COLUMN is_dependency INTEGER NOT NULL DEFAULT 0;");

			// The dependency slug has no foreign key because a mod can depend on something that is not installed.
			Execute(connection, transaction, """
				CREATE TABLE IF NOT EXISTS mod_dependencies (
					mod_slug        TEXT NOT NULL COLLATE NOCASE REFERENCES installed_mods(slug) ON DELETE CASCADE,
					dependency_slug TEXT NOT NULL COLLATE NOCASE,
					PRIMARY KEY (mod_slug, dependency_slug)
				);
				""");

			Execute(connection, transaction, "CREATE INDEX IF NOT EXISTS ix_mod_dependencies_dependency ON mod_dependencies(dependency_slug);");
		}

		if (currentVersion < 3)
		{
			// The id is pinned to 1 so the table can only ever hold the one record.
			Execute(connection, transaction, """
				CREATE TABLE IF NOT EXISTS game_patch (
					id             INTEGER PRIMARY KEY CHECK (id = 1),
					game_directory TEXT NOT NULL,
					branch         TEXT NOT NULL,
					build_id       TEXT,
					patched_at     TEXT NOT NULL
				);
				""");
		}

		if (currentVersion < 4)
		{
			// Nullable because none of this is known here for mods already installed.
			Execute(connection, transaction, "ALTER TABLE installed_mods ADD COLUMN name TEXT;");
			Execute(connection, transaction, "ALTER TABLE installed_mods ADD COLUMN thumbnail_url TEXT;");
			Execute(connection, transaction, "ALTER TABLE installed_mods ADD COLUMN thumbnail_sha256 TEXT;");
		}

		if (currentVersion < 5)
		{
			// Null for mods installed before there was more than one game version, which were all for Unity stable.
			Execute(connection, transaction, "ALTER TABLE installed_mods ADD COLUMN target TEXT;");
		}

		Execute(connection, transaction, $"PRAGMA user_version = {SchemaVersion};");

		transaction.Commit();
	}

	private static void Execute(SqliteConnection connection, string sql)
	{
		Execute(connection, null, sql);
	}

	private static void Execute(SqliteConnection connection, SqliteTransaction? transaction, string sql)
	{
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = sql;
		command.ExecuteNonQuery();
	}
}
