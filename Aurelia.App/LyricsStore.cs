using Microsoft.Data.Sqlite;

namespace Aurelia.App;

internal sealed record OnlineLyrics(string? Synced, string? Plain, bool Instrumental);

internal sealed class LyricsStore(string databasePath)
{
    public (string? Text, int Offset) Read(string key)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT lrc, offset_ms FROM lyrics WHERE track_key = $key";
        command.Parameters.AddWithValue("$key", key);
        using var reader = command.ExecuteReader();
        return reader.Read() ? (reader.IsDBNull(0) ? null : reader.GetString(0), reader.GetInt32(1)) : (null, 0);
    }

    public void SaveText(string key, string text) => Write(key, text, """
        INSERT INTO lyrics (track_key, lrc) VALUES ($key, $value)
        ON CONFLICT (track_key) DO UPDATE SET lrc = excluded.lrc
        """);

    public void SaveOffset(string key, int offset) => Write(key, offset, """
        INSERT INTO lyrics (track_key, offset_ms) VALUES ($key, $value)
        ON CONFLICT (track_key) DO UPDATE SET offset_ms = excluded.offset_ms
        """);

    public OnlineLyrics? ReadOnline(string key, string revision)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT synced, plain, instrumental FROM online_lyrics WHERE track_key = $key AND revision = $revision";
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$revision", revision);
        using var reader = command.ExecuteReader();
        return reader.Read() ? new OnlineLyrics(reader.IsDBNull(0) ? null : reader.GetString(0),
            reader.IsDBNull(1) ? null : reader.GetString(1), reader.GetBoolean(2)) : null;
    }

    public bool SaveOnline(string key, string revision, OnlineLyrics lyrics)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO online_lyrics (track_key, revision, synced, plain, instrumental)
            SELECT $key, $revision, $synced, $plain, $instrumental
            WHERE NOT EXISTS (SELECT 1 FROM lyrics WHERE track_key = $key AND lrc IS NOT NULL)
            ON CONFLICT (track_key) DO UPDATE SET revision = excluded.revision, synced = excluded.synced,
                plain = excluded.plain, instrumental = excluded.instrumental
            """;
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$revision", revision);
        command.Parameters.AddWithValue("$synced", (object?)lyrics.Synced ?? DBNull.Value);
        command.Parameters.AddWithValue("$plain", (object?)lyrics.Plain ?? DBNull.Value);
        command.Parameters.AddWithValue("$instrumental", lyrics.Instrumental);
        return command.ExecuteNonQuery() > 0;
    }

    private void Write(string key, object value, string sql)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$value", value);
        command.ExecuteNonQuery();
    }

    private SqliteConnection Open()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(databasePath)!);
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Pooling = false,
            DefaultTimeout = 5
        }.ToString());
        try
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE IF NOT EXISTS lyrics (
                    track_key TEXT NOT NULL PRIMARY KEY, lrc TEXT, offset_ms INTEGER NOT NULL DEFAULT 0
                );
                CREATE TABLE IF NOT EXISTS online_lyrics (
                    track_key TEXT NOT NULL PRIMARY KEY, revision TEXT NOT NULL,
                    synced TEXT, plain TEXT, instrumental INTEGER NOT NULL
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
