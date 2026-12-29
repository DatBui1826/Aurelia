using Microsoft.Data.Sqlite;

namespace Aurelia.App;

internal sealed class LocalLibraryCache
{
    private readonly string _connectionString;

    public LocalLibraryCache(string databasePath)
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
            CREATE TABLE IF NOT EXISTS local_track_cache (
                path TEXT PRIMARY KEY,
                mtime_ticks INTEGER NOT NULL,
                size_bytes INTEGER NOT NULL,
                title TEXT,
                artist TEXT,
                album TEXT,
                album_artist TEXT,
                disc INTEGER NOT NULL,
                track INTEGER NOT NULL,
                bits INTEGER NOT NULL,
                rate INTEGER NOT NULL,
                quality TEXT,
                duration TEXT,
                genres TEXT
            );
            """;
        cmd.ExecuteNonQuery();
    }

    public Dictionary<string, LocalFolderTrack> ReadAll()
    {
        var result = new Dictionary<string, LocalFolderTrack>(StringComparer.OrdinalIgnoreCase);
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT path, mtime_ticks, size_bytes, title, artist, album, album_artist,
                   disc, track, bits, rate, quality, duration, genres
            FROM local_track_cache;
            """;
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            string path = reader.GetString(0);
            long mtime = reader.GetInt64(1);
            result[path] = new LocalFolderTrack(
                Path: path,
                RelativePath: "",
                LastWriteTimeUtc: new DateTime(mtime, DateTimeKind.Utc),
                TagTitle: reader.IsDBNull(3) ? null : reader.GetString(3),
                Artist: reader.IsDBNull(4) ? null : reader.GetString(4),
                Album: reader.IsDBNull(5) ? null : reader.GetString(5),
                AlbumArtist: reader.IsDBNull(6) ? null : reader.GetString(6),
                DiscNumber: (uint)Math.Max(0, reader.GetInt64(7)),
                TrackNumber: (uint)Math.Max(0, reader.GetInt64(8)),
                BitsPerSample: reader.GetInt32(9),
                SampleRate: reader.GetInt32(10),
                Quality: reader.IsDBNull(11) ? null : reader.GetString(11),
                DurationText: reader.IsDBNull(12) ? null : reader.GetString(12),
                GenreTags: reader.IsDBNull(13) ? null : reader.GetString(13));
        }
        return result;
    }

    public void UpsertBatch(IEnumerable<LocalFolderTrack> tracks)
    {
        var list = tracks as IReadOnlyCollection<LocalFolderTrack> ?? tracks.ToArray();
        if (list.Count == 0) return;

        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO local_track_cache
                (path, mtime_ticks, size_bytes, title, artist, album, album_artist,
                 disc, track, bits, rate, quality, duration, genres)
            VALUES
                ($path, $mtime, $size, $title, $artist, $album, $album_artist,
                 $disc, $track, $bits, $rate, $quality, $duration, $genres)
            ON CONFLICT(path) DO UPDATE SET
                mtime_ticks = excluded.mtime_ticks,
                size_bytes = excluded.size_bytes,
                title = excluded.title,
                artist = excluded.artist,
                album = excluded.album,
                album_artist = excluded.album_artist,
                disc = excluded.disc,
                track = excluded.track,
                bits = excluded.bits,
                rate = excluded.rate,
                quality = excluded.quality,
                duration = excluded.duration,
                genres = excluded.genres;
            """;

        var pPath = cmd.Parameters.Add("$path", SqliteType.Text);
        var pMtime = cmd.Parameters.Add("$mtime", SqliteType.Integer);
        var pSize = cmd.Parameters.Add("$size", SqliteType.Integer);
        var pTitle = cmd.Parameters.Add("$title", SqliteType.Text);
        var pArtist = cmd.Parameters.Add("$artist", SqliteType.Text);
        var pAlbum = cmd.Parameters.Add("$album", SqliteType.Text);
        var pAlbumArtist = cmd.Parameters.Add("$album_artist", SqliteType.Text);
        var pDisc = cmd.Parameters.Add("$disc", SqliteType.Integer);
        var pTrack = cmd.Parameters.Add("$track", SqliteType.Integer);
        var pBits = cmd.Parameters.Add("$bits", SqliteType.Integer);
        var pRate = cmd.Parameters.Add("$rate", SqliteType.Integer);
        var pQuality = cmd.Parameters.Add("$quality", SqliteType.Text);
        var pDuration = cmd.Parameters.Add("$duration", SqliteType.Text);
        var pGenres = cmd.Parameters.Add("$genres", SqliteType.Text);

        foreach (var t in list)
        {
            pPath.Value = t.Path;
            pMtime.Value = t.LastWriteTimeUtc.Ticks;
            pSize.Value = 0L;
            pTitle.Value = (object?)t.TagTitle ?? DBNull.Value;
            pArtist.Value = (object?)t.Artist ?? DBNull.Value;
            pAlbum.Value = (object?)t.Album ?? DBNull.Value;
            pAlbumArtist.Value = (object?)t.AlbumArtist ?? DBNull.Value;
            pDisc.Value = (long)t.DiscNumber;
            pTrack.Value = (long)t.TrackNumber;
            pBits.Value = t.BitsPerSample;
            pRate.Value = t.SampleRate;
            pQuality.Value = (object?)t.Quality ?? DBNull.Value;
            pDuration.Value = (object?)t.DurationText ?? DBNull.Value;
            pGenres.Value = (object?)t.GenreTags ?? DBNull.Value;
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public void Invalidate(string path)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM local_track_cache WHERE path = $path COLLATE NOCASE;";
        cmd.Parameters.AddWithValue("$path", path);
        cmd.ExecuteNonQuery();
    }
}
