using Microsoft.Data.Sqlite;

namespace Aurelia.App.Drive;

internal sealed record DriveTrack(string AccountId, string FileId, string Name, long Size, string Revision, string? Md5);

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
