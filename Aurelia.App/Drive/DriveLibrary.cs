using System.Diagnostics;
using Microsoft.Data.Sqlite;

namespace Aurelia.App.Drive;

internal readonly record struct DriveTrackId(string AccountId, string FileId);

internal sealed record DriveFolder(string AccountId, string FolderId, string Name);

internal sealed record DriveTrack(string AccountId, string FileId, string Name, long Size, string Revision, string? Md5)
{
    internal DriveTrackId Id => new(AccountId, FileId);
}

internal sealed record DriveLibraryEntry(DriveTrack Track, AudioFileTags? Tags = null)
{
    public string Label => string.Join(" · ", new[] { Tags?.Title ?? Track.Name, Tags?.Artist, Tags?.Album }.OfType<string>());
    public string FileName => Track.Name;
    public string Details => Tags is null ? FileName : $"{Label}\nFile gốc · {FileName}";
}

internal sealed class DriveLibrary(string path)
{
    internal readonly record struct TrackChanges(int Added, int Updated);

    public IReadOnlyList<DriveFolder> ListFolders(string accountId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT folder_id, name FROM drive_folders WHERE account_id = $account ORDER BY name COLLATE NOCASE, folder_id";
        command.Parameters.AddWithValue("$account", accountId);
        using var reader = command.ExecuteReader();
        var folders = new List<DriveFolder>();
        while (reader.Read())
        {
            folders.Add(new DriveFolder(accountId, reader.GetString(0), reader.GetString(1)));
        }
        return folders;
    }

    public IReadOnlyList<DriveLibraryEntry> List()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT t.account_id, t.file_id, t.name, t.size, t.revision, t.md5,
                a.title, a.artist, a.album, b.album_artist, b.disc_number, b.track_number
            FROM tracks AS t LEFT JOIN drive_audio_tags AS a
                ON a.account_id = t.account_id AND a.file_id = t.file_id AND a.revision = t.revision
            LEFT JOIN drive_album_tags AS b
                ON b.account_id = a.account_id AND b.file_id = a.file_id AND b.revision = a.revision
            ORDER BY t.name COLLATE NOCASE, t.account_id, t.file_id
            """;
        using var reader = command.ExecuteReader();
        var tracks = new List<DriveLibraryEntry>();
        while (reader.Read())
        {
            var track = new DriveTrack(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetInt64(3),
                reader.GetString(4), ReadText(reader, 5));
            tracks.Add(new DriveLibraryEntry(track, ReadTags(reader, 6)));
        }

        return tracks;
    }

    public AudioFileTags? IndexAudioTags(DriveTrack track, string audioPath, CancellationToken cancellationToken = default)
    {
        try
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return null;
            }

            using var connection = Open();
            using var command = connection.CreateCommand();
            command.Parameters.AddWithValue("$account", track.AccountId);
            command.Parameters.AddWithValue("$file", track.FileId);
            command.Parameters.AddWithValue("$revision", track.Revision);
            command.CommandText = """
                SELECT b.revision, a.title, a.artist, a.album, b.album_artist, b.disc_number, b.track_number
                FROM tracks AS t LEFT JOIN drive_audio_tags AS a
                    ON a.account_id = t.account_id AND a.file_id = t.file_id AND a.revision = t.revision
                LEFT JOIN drive_album_tags AS b
                    ON b.account_id = a.account_id AND b.file_id = a.file_id AND b.revision = a.revision
                WHERE t.account_id = $account AND t.file_id = $file AND t.revision = $revision
                """;
            using (var reader = command.ExecuteReader())
            {
                if (!reader.Read())
                {
                    return null;
                }
                if (!reader.IsDBNull(0))
                {
                    return ReadTags(reader, 1);
                }
            }

            using var audio = TagLib.File.Create(audioPath, TagLib.ReadStyle.None);
            var raw = AudioFileTags.FromTag(audio.Tag);
            var tags = raw with
            {
                Title = BoundedTag(raw.Title), Artist = BoundedTag(raw.Artist), Album = BoundedTag(raw.Album),
                AlbumArtist = BoundedTag(raw.AlbumArtist)
            };
            if (cancellationToken.IsCancellationRequested)
            {
                return null;
            }
            using var transaction = connection.BeginTransaction();
            command.Transaction = transaction;
            command.Parameters.AddWithValue("$title", (object?)tags.Title ?? DBNull.Value);
            command.Parameters.AddWithValue("$artist", (object?)tags.Artist ?? DBNull.Value);
            command.Parameters.AddWithValue("$album", (object?)tags.Album ?? DBNull.Value);
            command.Parameters.AddWithValue("$albumArtist", (object?)tags.AlbumArtist ?? DBNull.Value);
            command.Parameters.AddWithValue("$disc", (long)tags.DiscNumber);
            command.Parameters.AddWithValue("$track", (long)tags.TrackNumber);
            command.CommandText = """
                INSERT INTO drive_audio_tags (account_id, file_id, revision, title, artist, album)
                SELECT $account, $file, $revision, $title, $artist, $album FROM tracks
                WHERE account_id = $account AND file_id = $file AND revision = $revision
                ON CONFLICT (account_id, file_id) DO UPDATE SET revision = excluded.revision,
                    title = excluded.title, artist = excluded.artist, album = excluded.album;
                INSERT INTO drive_album_tags (account_id, file_id, revision, album_artist, disc_number, track_number)
                SELECT $account, $file, $revision, $albumArtist, $disc, $track FROM tracks
                WHERE account_id = $account AND file_id = $file AND revision = $revision
                ON CONFLICT (account_id, file_id) DO UPDATE SET revision = excluded.revision,
                    album_artist = excluded.album_artist, disc_number = excluded.disc_number, track_number = excluded.track_number;
                """;
            if (cancellationToken.IsCancellationRequested)
            {
                return null;
            }
            int written = command.ExecuteNonQuery();
            transaction.Commit();
            return written > 0 && !tags.IsEmpty ? tags : null;
        }
        catch (Exception exception) when (exception is SqliteException || AudioFileTags.IsReadError(exception))
        {
            Debug.WriteLine(exception);
            return null;
        }
    }

    private static string? ReadText(SqliteDataReader reader, int column) => reader.IsDBNull(column) ? null : reader.GetString(column);

    private static AudioFileTags? ReadTags(SqliteDataReader reader, int start)
    {
        var tags = new AudioFileTags(ReadText(reader, start), ReadText(reader, start + 1), ReadText(reader, start + 2),
            ReadText(reader, start + 3), ReadNumber(reader, start + 4), ReadNumber(reader, start + 5));
        return tags.IsEmpty ? null : tags;
    }

    private static uint ReadNumber(SqliteDataReader reader, int column) => reader.IsDBNull(column) ? 0 : (uint)reader.GetInt64(column);

    private static string? BoundedTag(string? value) => value is { Length: <= 512 } ? value : null;

    public void Save(IEnumerable<DriveTrack> tracks) => Save(tracks, [], CancellationToken.None);

    public TrackChanges Save(IEnumerable<DriveTrack> tracks, IReadOnlyList<DriveFolder> folders, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO tracks (account_id, file_id, name, size, revision, md5)
            VALUES ($account, $file, $name, $size, $revision, $md5)
            ON CONFLICT (account_id, file_id) DO UPDATE SET name = excluded.name, size = excluded.size,
                revision = excluded.revision, md5 = excluded.md5
            WHERE tracks.name IS NOT excluded.name OR tracks.size IS NOT excluded.size OR
                tracks.revision IS NOT excluded.revision OR tracks.md5 IS NOT excluded.md5
            """;
        var account = command.Parameters.Add("$account", SqliteType.Text);
        var file = command.Parameters.Add("$file", SqliteType.Text);
        var name = command.Parameters.Add("$name", SqliteType.Text);
        var size = command.Parameters.Add("$size", SqliteType.Integer);
        var revision = command.Parameters.Add("$revision", SqliteType.Text);
        var md5 = command.Parameters.Add("$md5", SqliteType.Text);
        using var exists = connection.CreateCommand();
        exists.Transaction = transaction;
        exists.CommandText = "SELECT EXISTS (SELECT 1 FROM tracks WHERE account_id = $account AND file_id = $file)";
        var knownAccount = exists.Parameters.Add("$account", SqliteType.Text);
        var knownFile = exists.Parameters.Add("$file", SqliteType.Text);
        int added = 0;
        int updated = 0;
        foreach (var track in tracks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            knownAccount.Value = account.Value = track.AccountId;
            knownFile.Value = file.Value = track.FileId;
            name.Value = track.Name;
            size.Value = track.Size;
            revision.Value = track.Revision;
            md5.Value = (object?)track.Md5 ?? DBNull.Value;
            bool known = exists.ExecuteScalar() is 1L;
            if (command.ExecuteNonQuery() > 0)
            {
                if (known)
                {
                    updated++;
                }
                else
                {
                    added++;
                }
            }
        }

        SaveFolders(connection, transaction, folders, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        transaction.Commit();
        return new TrackChanges(added, updated);
    }

    private static void SaveFolders(SqliteConnection connection, SqliteTransaction transaction, IReadOnlyList<DriveFolder> folders,
        CancellationToken cancellationToken)
    {
        if (folders.Count == 0)
        {
            return;
        }

        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO drive_folders (account_id, folder_id, name) VALUES ($account, $folder, $name)
            ON CONFLICT (account_id, folder_id) DO UPDATE SET name = excluded.name WHERE drive_folders.name IS NOT excluded.name
            """;
        var account = command.Parameters.Add("$account", SqliteType.Text);
        var id = command.Parameters.Add("$folder", SqliteType.Text);
        var name = command.Parameters.Add("$name", SqliteType.Text);
        foreach (var folder in folders)
        {
            cancellationToken.ThrowIfCancellationRequested();
            account.Value = folder.AccountId;
            id.Value = folder.FolderId;
            name.Value = folder.Name;
            command.ExecuteNonQuery();
        }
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
                CREATE TABLE IF NOT EXISTS drive_folders (
                    account_id TEXT NOT NULL, folder_id TEXT NOT NULL, name TEXT NOT NULL,
                    PRIMARY KEY (account_id, folder_id)
                );
                CREATE TABLE IF NOT EXISTS drive_audio_tags (
                    account_id TEXT NOT NULL, file_id TEXT NOT NULL, revision TEXT NOT NULL,
                    title TEXT, artist TEXT, album TEXT,
                    PRIMARY KEY (account_id, file_id)
                );
                CREATE TABLE IF NOT EXISTS drive_album_tags (
                    account_id TEXT NOT NULL, file_id TEXT NOT NULL, revision TEXT NOT NULL,
                    album_artist TEXT, disc_number INTEGER NOT NULL, track_number INTEGER NOT NULL,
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
