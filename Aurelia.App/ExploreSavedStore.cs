using Microsoft.Data.Sqlite;

namespace Aurelia.App;

internal sealed class ExploreSavedStore(string databasePath)
{
    public IReadOnlyList<string> ReadAll()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT sample_id FROM explore_saved ORDER BY rowid";
        using var reader = command.ExecuteReader();
        var ids = new List<string>();
        while (reader.Read())
        {
            ids.Add(reader.GetString(0));
        }
        return ids;
    }

    public void SetSaved(string id, bool saved)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = saved
            ? "INSERT INTO explore_saved (sample_id) VALUES ($id) ON CONFLICT (sample_id) DO NOTHING"
            : "DELETE FROM explore_saved WHERE sample_id = $id";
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
            command.CommandText = "CREATE TABLE IF NOT EXISTS explore_saved (sample_id TEXT NOT NULL PRIMARY KEY)";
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
