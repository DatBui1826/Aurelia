using Microsoft.Data.Sqlite;

namespace Aurelia.App;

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
