using Microsoft.Data.Sqlite;

namespace Aurelia.App;

internal sealed class ExploreSavedStore(string databasePath)
{
    public IReadOnlyList<string> ReadAll() => Read("SELECT sample_id FROM explore_saved ORDER BY rowid");

    public IReadOnlyList<string> ReadFavorites() => Read("SELECT track_key FROM favorite_tracks");

    private IReadOnlyList<string> Read(string sql)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        using var reader = command.ExecuteReader();
        var ids = new List<string>();
        while (reader.Read())
        {
            ids.Add(reader.GetString(0));
        }
        return ids;
    }

    public void SetSaved(string id, bool saved) => Write(id, saved
        ? "INSERT INTO explore_saved (sample_id) VALUES ($id) ON CONFLICT (sample_id) DO NOTHING"
        : "DELETE FROM explore_saved WHERE sample_id = $id");

    public void SetFavorite(string key, bool liked) => Write(key, liked
        ? "INSERT INTO favorite_tracks (track_key) VALUES ($id) ON CONFLICT (track_key) DO NOTHING"
        : "DELETE FROM favorite_tracks WHERE track_key = $id");

    private void Write(string id, string sql)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("$id", id);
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
                CREATE TABLE IF NOT EXISTS explore_saved (sample_id TEXT NOT NULL PRIMARY KEY);
                CREATE TABLE IF NOT EXISTS favorite_tracks (track_key TEXT NOT NULL PRIMARY KEY);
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
