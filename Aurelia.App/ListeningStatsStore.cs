using Microsoft.Data.Sqlite;

namespace Aurelia.App;

internal sealed record TrackStatRow(string Path, string Title, string Artist, int PlayCount, double TotalSeconds);
internal sealed record ArtistStatRow(string Artist, int PlayCount, double TotalSeconds);
internal sealed record ListeningStatsSummary(int TotalPlays, double TotalSeconds, IReadOnlyList<TrackStatRow> TopTracks, IReadOnlyList<ArtistStatRow> TopArtists);

internal sealed class ListeningStatsStore
{
    private readonly string _connectionString;

    public ListeningStatsStore(string databasePath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(databasePath)!);
        _connectionString = new SqliteConnectionStringBuilder { DataSource = databasePath, Pooling = false }.ToString();
        EnsureSchema();
    }

    private SqliteConnection OpenConnection()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        return conn;
    }

    private void EnsureSchema()
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS listening_stats (
                path TEXT PRIMARY KEY,
                title TEXT NOT NULL,
                artist TEXT NOT NULL,
                play_count INTEGER NOT NULL,
                total_seconds REAL NOT NULL,
                last_played_utc INTEGER NOT NULL
            );
            """;
        cmd.ExecuteNonQuery();
    }

    public void Record(string path, string title, string artist, double seconds, bool incrementPlayCount)
    {
        if (string.IsNullOrWhiteSpace(path) || (seconds <= 0 && !incrementPlayCount)) return;
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO listening_stats (path, title, artist, play_count, total_seconds, last_played_utc)
            VALUES ($path, $title, $artist, $plays, $sec, $now)
            ON CONFLICT(path) DO UPDATE SET
                title = excluded.title,
                artist = excluded.artist,
                play_count = listening_stats.play_count + excluded.play_count,
                total_seconds = listening_stats.total_seconds + excluded.total_seconds,
                last_played_utc = excluded.last_played_utc;
            """;
        cmd.Parameters.AddWithValue("$path", path);
        cmd.Parameters.AddWithValue("$title", string.IsNullOrWhiteSpace(title) ? Path.GetFileNameWithoutExtension(path) : title.Trim());
        cmd.Parameters.AddWithValue("$artist", string.IsNullOrWhiteSpace(artist) ? "Chưa rõ nghệ sĩ" : artist.Trim());
        cmd.Parameters.AddWithValue("$plays", incrementPlayCount ? 1 : 0);
        cmd.Parameters.AddWithValue("$sec", Math.Max(0, seconds));
        cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        cmd.ExecuteNonQuery();
    }

    public ListeningStatsSummary ReadSummary(int topLimit = 10)
    {
        using var conn = OpenConnection();
        int totalPlays = 0;
        double totalSeconds = 0;
        using (var totals = conn.CreateCommand())
        {
            totals.CommandText = "SELECT COALESCE(SUM(play_count), 0), COALESCE(SUM(total_seconds), 0) FROM listening_stats;";
            using var r = totals.ExecuteReader();
            if (r.Read())
            {
                totalPlays = r.GetInt32(0);
                totalSeconds = r.GetDouble(1);
            }
        }

        var topTracks = new List<TrackStatRow>();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT path, title, artist, play_count, total_seconds
                FROM listening_stats
                WHERE play_count > 0 OR total_seconds >= 10
                ORDER BY play_count DESC, total_seconds DESC
                LIMIT $limit;
                """;
            cmd.Parameters.AddWithValue("$limit", topLimit);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                topTracks.Add(new TrackStatRow(r.GetString(0), r.GetString(1), r.GetString(2), r.GetInt32(3), r.GetDouble(4)));
            }
        }

        var topArtists = new List<ArtistStatRow>();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT artist, SUM(play_count) AS plays, SUM(total_seconds) AS secs
                FROM listening_stats
                WHERE play_count > 0 OR total_seconds >= 10
                GROUP BY artist COLLATE NOCASE
                ORDER BY plays DESC, secs DESC
                LIMIT 5;
                """;
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                topArtists.Add(new ArtistStatRow(r.GetString(0), r.GetInt32(1), r.GetDouble(2)));
            }
        }

        return new ListeningStatsSummary(totalPlays, totalSeconds, topTracks, topArtists);
    }

    public void Clear()
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM listening_stats;";
        cmd.ExecuteNonQuery();
    }
}
