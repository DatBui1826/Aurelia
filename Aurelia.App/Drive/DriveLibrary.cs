using Microsoft.Data.Sqlite;

namespace Aurelia.App.Drive;

internal readonly record struct DriveTrackId(string AccountId, string FileId);

internal sealed record DriveTrack(string AccountId, string FileId, string Name, long Size, string Revision, string? Md5)
{
    internal DriveTrackId Id => new(AccountId, FileId);
}

internal sealed class DriveLibrary(string path)
{
    public IReadOnlyList<DriveTrack> List()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT account_id, file_id, name, size, revision, md5 FROM tracks ORDER BY name COLLATE NOCASE, account_id, file_id";
        using var reader = command.ExecuteReader();
        var tracks = new List<DriveTrack>();
        while (reader.Read())
        {
            tracks.Add(new DriveTrack(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetInt64(3),
                reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetString(5)));
        }

        return tracks;
    }

    public void Save(IEnumerable<DriveTrack> tracks)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO tracks (account_id, file_id, name, size, revision, md5)
            VALUES ($account, $file, $name, $size, $revision, $md5)
            ON CONFLICT (account_id, file_id) DO UPDATE SET name = excluded.name, size = excluded.size,
                revision = excluded.revision, md5 = excluded.md5
            """;
        var account = command.Parameters.Add("$account", SqliteType.Text);
        var file = command.Parameters.Add("$file", SqliteType.Text);
        var name = command.Parameters.Add("$name", SqliteType.Text);
        var size = command.Parameters.Add("$size", SqliteType.Integer);
        var revision = command.Parameters.Add("$revision", SqliteType.Text);
        var md5 = command.Parameters.Add("$md5", SqliteType.Text);
        foreach (var track in tracks)
        {
            account.Value = track.AccountId;
            file.Value = track.FileId;
            name.Value = track.Name;
            size.Value = track.Size;
            revision.Value = track.Revision;
            md5.Value = (object?)track.Md5 ?? DBNull.Value;
            command.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    public DriveTrack? FindOfflineTrack(DriveTrack selected)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT name, size, revision, md5 FROM tracks
            WHERE account_id = $account AND file_id = $file AND NOT EXISTS (
                SELECT 1 FROM drive_offline_blocks WHERE account_id = $account AND file_id = $file
            )
            """;
        command.Parameters.AddWithValue("$account", selected.AccountId);
        command.Parameters.AddWithValue("$file", selected.FileId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? new DriveTrack(selected.AccountId, selected.FileId, reader.GetString(0), reader.GetInt64(1),
            reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3)) : null;
    }

    public void SetOfflineBlocked(DriveTrack track, bool blocked)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = blocked
            ? "INSERT OR IGNORE INTO drive_offline_blocks (account_id, file_id) VALUES ($account, $file)"
            : "DELETE FROM drive_offline_blocks WHERE account_id = $account AND file_id = $file";
        command.Parameters.AddWithValue("$account", track.AccountId);
        command.Parameters.AddWithValue("$file", track.FileId);
        command.ExecuteNonQuery();
    }

    private SqliteConnection Open()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Pooling = false,
            DefaultTimeout = 5
        }.ToString());
        try
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE IF NOT EXISTS tracks (
                    account_id TEXT NOT NULL, file_id TEXT NOT NULL, name TEXT NOT NULL,
                    size INTEGER NOT NULL, revision TEXT NOT NULL, md5 TEXT,
                    PRIMARY KEY (account_id, file_id)
                );
                CREATE TABLE IF NOT EXISTS drive_offline_blocks (
                    account_id TEXT NOT NULL, file_id TEXT NOT NULL,
                    PRIMARY KEY (account_id, file_id)
                );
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
