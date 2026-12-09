using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Aurelia.App.Drive;

internal sealed record DrivePlaylist(string Id, string Name, IReadOnlyList<DriveTrackId> Tracks, long Revision);

internal sealed class DrivePlaylistStore(string path)
{
    public const int NameLimit = 60;

    public IReadOnlyList<DrivePlaylist> ReadAll()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, name, tracks, revision FROM drive_playlists ORDER BY name_key";
        using var reader = command.ExecuteReader();
        var lists = new List<DrivePlaylist>();
        while (reader.Read())
        {
            var tracks = JsonSerializer.Deserialize<DriveTrackId[]>(reader.GetString(2)) ??
                throw new InvalidDataException("Danh sách bài hát bị thiếu.");
            lists.Add(new DrivePlaylist(reader.GetString(0), reader.GetString(1), tracks, reader.GetInt64(3)));
        }
        return lists;
    }

    public DrivePlaylist? Create(string name, IEnumerable<DriveTrackId> tracks, bool copy = false)
    {
        name = NormalizeName(name);
        var ids = tracks.Distinct().ToArray();
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO drive_playlists (id, name, name_key, tracks, revision) VALUES ($id, $name, $key, $tracks, 1)
            ON CONFLICT (name_key) DO NOTHING
            """;
        string id = Guid.NewGuid().ToString("N");
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$tracks", JsonSerializer.Serialize(ids));
        var nameParameter = command.Parameters.AddWithValue("$name", name);
        var keyParameter = command.Parameters.AddWithValue("$key", NameKey(name));
        string candidate = name;
        for (int number = 2; command.ExecuteNonQuery() == 0; number++)
        {
            if (!copy)
            {
                return null;
            }
            string suffix = $" ({number})";
            candidate = FitName(name, NameLimit - suffix.Length) + suffix;
            nameParameter.Value = candidate;
            keyParameter.Value = NameKey(candidate);
        }
        transaction.Commit();
        return new DrivePlaylist(id, candidate, ids, 1);
    }

    public DrivePlaylist? Update(DrivePlaylist original, string name, IEnumerable<DriveTrackId> tracks)
    {
        name = NormalizeName(name);
        var ids = tracks.Distinct().ToArray();
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE drive_playlists SET name = $name, name_key = $key, tracks = $tracks, revision = revision + 1
            WHERE id = $id AND revision = $revision AND NOT EXISTS (
                SELECT 1 FROM drive_playlists AS other WHERE other.name_key = $key AND other.id <> $id
            )
            """;
        command.Parameters.AddWithValue("$id", original.Id);
        command.Parameters.AddWithValue("$revision", original.Revision);
        command.Parameters.AddWithValue("$name", name);
        command.Parameters.AddWithValue("$key", NameKey(name));
        command.Parameters.AddWithValue("$tracks", JsonSerializer.Serialize(ids));
        return command.ExecuteNonQuery() == 0 ? null : new DrivePlaylist(original.Id, name, ids, original.Revision + 1);
    }

    public static string NormalizeName(string value)
    {
        string name = value.Trim().Normalize(NormalizationForm.FormC);
        if (name.Length is < 1 or > NameLimit || name.Any(char.IsControl))
        {
            throw new ArgumentException($"Tên playlist cần từ 1 đến {NameLimit} ký tự trên một dòng.");
        }
        return name;
    }

    public static string FitName(string name, int limit = NameLimit)
    {
        if (name.Length <= limit) return name;
        int length = char.IsHighSurrogate(name[limit - 1]) ? limit - 1 : limit;
        return name[..length].TrimEnd();
    }

    private static string NameKey(string value) => value.ToUpperInvariant();

    private SqliteConnection Open()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Pooling = false, DefaultTimeout = 5,
        }.ToString());
        try
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE IF NOT EXISTS drive_playlists (
                    id TEXT NOT NULL PRIMARY KEY, name TEXT NOT NULL, name_key TEXT NOT NULL UNIQUE,
                    tracks TEXT NOT NULL, revision INTEGER NOT NULL
                )
                """;
            command.ExecuteNonQuery();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }
}
