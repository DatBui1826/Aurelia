using System.Diagnostics;
using Aurelia.Audio;
using Microsoft.Data.Sqlite;

namespace Aurelia.App.Drive;

internal readonly record struct DriveTrackId(string AccountId, string FileId);
internal readonly record struct DriveFolderId(string AccountId, string FolderId);

internal sealed record DriveFolder(string AccountId, string FolderId, string Name, string TrackingId = "")
{
    public DateTimeOffset? LastSuccessfulScanUtc { get; init; }
    public DateTimeOffset? LastUnavailableCheckUtc { get; init; }
    public Uri? BrowserUri => DriveItemId.GetFolderBrowserUri(FolderId);
}
internal sealed record DriveFolderListing(DriveFolder Folder, IReadOnlyList<DriveTrack> Tracks);
internal sealed record DriveFolderMembership(DriveFolderId Id, string Name, IReadOnlySet<DriveTrackId> Tracks, bool HasAccessWarning);

internal sealed record DriveTrack(string AccountId, string FileId, string Name, long Size, string Revision, string? Md5)
{
    internal DriveTrackId Id => new(AccountId, FileId);
}

internal sealed record DriveAudioFormat(int Bits, int Rate, TimeSpan? Duration)
{
    public bool IsHiRes => TrackFormat.IsHighResolution(Bits, Rate);
    public string Label => $"FLAC {Bits} bit / {Rate / 1000d:0.###} kHz";
}

internal sealed record DriveLibraryEntry(DriveTrack Track, AudioFileTags? Tags = null, DriveAudioFormat? Format = null, bool GenresIndexed = false)
{
    public string Title => Tags?.Title ?? Track.Name;
    public string Credits => string.Join(" · ", new[] { Tags?.Artist ?? Tags?.AlbumArtist, Tags?.Album }.OfType<string>());
    public string Label => string.Join(" · ", new[] { Title, Tags?.Artist, Tags?.Album }.OfType<string>());
    public string FileName => Track.Name;
    public string Details => Tags is null ? FileName : $"{Label}\nFile gốc · {FileName}";
    public string Quality => Format?.Label ?? "FLAC";
    public string Length => Format?.Duration is { } duration
        ? duration.TotalHours >= 1 ? duration.ToString(@"h\:mm\:ss") : duration.ToString(@"m\:ss")
        : "—";
}

internal sealed class DriveLibrary(string path, TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    internal readonly record struct TrackChanges(int Added, int Updated);
    internal readonly record struct FolderRefreshChanges(int Checked, TrackChanges Tracks, int Unavailable);

    public IReadOnlyList<DriveFolder> ListFolders(string accountId, bool startupRefreshOnly = false)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT folder_id, name, tracking_id, last_successful_scan_ms, last_unavailable_check_ms FROM drive_folders
            WHERE account_id = $account AND ($startupOnly = 0 OR EXISTS (
                SELECT 1 FROM drive_startup_folder_refresh WHERE account_id = $account
            )) ORDER BY name COLLATE NOCASE, folder_id
            """;
        command.Parameters.AddWithValue("$account", accountId);
        command.Parameters.AddWithValue("$startupOnly", startupRefreshOnly);
        using var reader = command.ExecuteReader();
        var folders = new List<DriveFolder>();
        while (reader.Read())
        {
            folders.Add(new DriveFolder(accountId, reader.GetString(0), reader.GetString(1), reader.GetString(2))
            {
                LastSuccessfulScanUtc = reader.IsDBNull(3) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(3)),
                LastUnavailableCheckUtc = reader.IsDBNull(4) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(4))
            });
        }
        return folders;
    }

    public IReadOnlyList<DriveFolder> ListFoldersToRetry(string accountId, IReadOnlyList<DriveFolder> shownFolders)
    {
        var shownWarnings = shownFolders.Where(folder => folder.AccountId == accountId && folder.LastUnavailableCheckUtc is not null)
            .Select(folder => (folder.FolderId, folder.TrackingId)).ToHashSet();
        if (shownWarnings.Count == 0)
        {
            return [];
        }

        return ListFolders(accountId).Where(folder => folder.LastUnavailableCheckUtc is not null &&
            shownWarnings.Contains((folder.FolderId, folder.TrackingId))).ToArray();
    }

    public bool IsStartupFolderRefreshEnabled(string accountId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM drive_startup_folder_refresh WHERE account_id = $account";
        command.Parameters.AddWithValue("$account", accountId);
        return command.ExecuteScalar() is not null;
    }

    public void SetStartupFolderRefreshEnabled(string accountId, bool enabled)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = enabled ? "INSERT OR IGNORE INTO drive_startup_folder_refresh (account_id) VALUES ($account)" :
            "DELETE FROM drive_startup_folder_refresh WHERE account_id = $account";
        command.Parameters.AddWithValue("$account", accountId);
        command.ExecuteNonQuery();
    }

    public bool ForgetFolder(DriveFolder folder, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "DELETE FROM drive_folders WHERE account_id = $account AND folder_id = $folder AND tracking_id = $tracking";
        command.Parameters.AddWithValue("$account", folder.AccountId);
        command.Parameters.AddWithValue("$folder", folder.FolderId);
        command.Parameters.AddWithValue("$tracking", folder.TrackingId);
        cancellationToken.ThrowIfCancellationRequested();
        bool removed = command.ExecuteNonQuery() > 0;
        if (removed)
        {
            command.CommandText = "DELETE FROM drive_folder_tracks WHERE account_id = $account AND folder_id = $folder AND tracking_id = $tracking";
            command.ExecuteNonQuery();
        }
        cancellationToken.ThrowIfCancellationRequested();
        transaction.Commit();
        return removed;
    }

    public IReadOnlyList<DriveLibraryEntry> List()
    {
        using var connection = Open();
        return ReadTracks(connection);
    }

    public (IReadOnlyList<DriveLibraryEntry> Tracks, IReadOnlyList<DriveFolderMembership> Folders) ReadContents()
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: true);
        var tracks = ReadTracks(connection, transaction);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT f.account_id, f.folder_id, f.name, m.file_id, f.last_unavailable_check_ms IS NOT NULL FROM drive_folders AS f
            LEFT JOIN drive_folder_tracks AS m
                ON m.account_id = f.account_id AND m.folder_id = f.folder_id AND m.tracking_id = f.tracking_id
            """;
        var folders = new Dictionary<DriveFolderId, (string Name, HashSet<DriveTrackId> Tracks, bool HasAccessWarning)>();
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                var id = new DriveFolderId(reader.GetString(0), reader.GetString(1));
                if (!folders.TryGetValue(id, out var folder))
                {
                    folder = (reader.GetString(2), [], reader.GetBoolean(4));
                    folders.Add(id, folder);
                }
                if (!reader.IsDBNull(3))
                {
                    folder.Tracks.Add(new DriveTrackId(id.AccountId, reader.GetString(3)));
                }
            }
        }
        transaction.Commit();
        return (tracks, folders.Select(pair => new DriveFolderMembership(pair.Key, pair.Value.Name, pair.Value.Tracks,
            pair.Value.HasAccessWarning)).ToArray());
    }

    private static IReadOnlyList<DriveLibraryEntry> ReadTracks(SqliteConnection connection, SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT t.account_id, t.file_id, t.name, t.size, t.revision, t.md5,
                a.title, a.artist, a.album, b.album_artist, b.disc_number, b.track_number,
                c.bits, c.rate, c.duration_ticks, g.genres, g.revision
            FROM tracks AS t LEFT JOIN drive_audio_tags AS a
                ON a.account_id = t.account_id AND a.file_id = t.file_id AND a.revision = t.revision
            LEFT JOIN drive_album_tags AS b
                ON b.account_id = a.account_id AND b.file_id = a.file_id AND b.revision = a.revision
            LEFT JOIN drive_audio_format AS c
                ON c.account_id = t.account_id AND c.file_id = t.file_id AND c.revision = t.revision
            LEFT JOIN drive_genre_tags AS g
                ON g.account_id = t.account_id AND g.file_id = t.file_id AND g.revision = t.revision
            ORDER BY t.name COLLATE NOCASE, t.account_id, t.file_id
            """;
        using var reader = command.ExecuteReader();
        var tracks = new List<DriveLibraryEntry>();
        while (reader.Read())
        {
            var track = new DriveTrack(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetInt64(3),
                reader.GetString(4), ReadText(reader, 5));
            var format = reader.IsDBNull(12) ? null : new DriveAudioFormat(reader.GetInt32(12), reader.GetInt32(13),
                reader.IsDBNull(14) ? null : TimeSpan.FromTicks(reader.GetInt64(14)));
            tracks.Add(new DriveLibraryEntry(track, ReadTags(reader, 6, ReadText(reader, 15)), format, !reader.IsDBNull(16)));
        }

        return tracks;
    }

    public AudioFileTags? IndexAudioTags(DriveTrack track, string audioPath, CancellationToken cancellationToken = default)
    {
        AudioFileTags? storedTags = null;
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
                SELECT b.revision, a.title, a.artist, a.album, b.album_artist, b.disc_number, b.track_number, c.revision,
                    g.genres, g.revision
                FROM tracks AS t LEFT JOIN drive_audio_tags AS a
                    ON a.account_id = t.account_id AND a.file_id = t.file_id AND a.revision = t.revision
                LEFT JOIN drive_album_tags AS b
                    ON b.account_id = a.account_id AND b.file_id = a.file_id AND b.revision = a.revision
                LEFT JOIN drive_audio_format AS c
                    ON c.account_id = t.account_id AND c.file_id = t.file_id AND c.revision = t.revision
                LEFT JOIN drive_genre_tags AS g
                    ON g.account_id = t.account_id AND g.file_id = t.file_id AND g.revision = t.revision
                WHERE t.account_id = $account AND t.file_id = $file AND t.revision = $revision
                """;
            bool allTagsIndexed;
            bool formatIndexed;
            using (var reader = command.ExecuteReader())
            {
                if (!reader.Read())
                {
                    return null;
                }
                allTagsIndexed = !reader.IsDBNull(0) && !reader.IsDBNull(9);
                formatIndexed = !reader.IsDBNull(7);
                storedTags = ReadTags(reader, 1, ReadText(reader, 8));
                if (allTagsIndexed && formatIndexed)
                {
                    return storedTags;
                }
            }

            if (!formatIndexed && TryReadDriveFormat(audioPath) is { } format && !cancellationToken.IsCancellationRequested)
            {
                command.Parameters.AddWithValue("$bits", format.Bits);
                command.Parameters.AddWithValue("$rate", format.Rate);
                command.Parameters.AddWithValue("$duration", (object?)format.Duration?.Ticks ?? DBNull.Value);
                command.CommandText = """
                    INSERT INTO drive_audio_format (account_id, file_id, revision, bits, rate, duration_ticks)
                    SELECT $account, $file, $revision, $bits, $rate, $duration FROM tracks
                    WHERE account_id = $account AND file_id = $file AND revision = $revision
                    ON CONFLICT (account_id, file_id) DO UPDATE SET revision = excluded.revision, bits = excluded.bits,
                        rate = excluded.rate, duration_ticks = excluded.duration_ticks;
                    """;
                command.ExecuteNonQuery();
            }
            if (allTagsIndexed || cancellationToken.IsCancellationRequested)
            {
                return storedTags;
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
            command.Parameters.AddWithValue("$genres", (object?)tags.GenreTags ?? DBNull.Value);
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
                INSERT INTO drive_genre_tags (account_id, file_id, revision, genres)
                SELECT $account, $file, $revision, $genres FROM tracks
                WHERE account_id = $account AND file_id = $file AND revision = $revision
                ON CONFLICT (account_id, file_id) DO UPDATE SET revision = excluded.revision, genres = excluded.genres;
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
            return storedTags;
        }
    }

    private static string? ReadText(SqliteDataReader reader, int column) => reader.IsDBNull(column) ? null : reader.GetString(column);

    private static DriveAudioFormat? TryReadDriveFormat(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var format = TrackFormat.ReadFlac(stream, out var duration);
            return new DriveAudioFormat(format.BitsPerSample, format.SampleRate, duration);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static AudioFileTags? ReadTags(SqliteDataReader reader, int start, string? genres)
    {
        var tags = new AudioFileTags(ReadText(reader, start), ReadText(reader, start + 1), ReadText(reader, start + 2),
            ReadText(reader, start + 3), ReadNumber(reader, start + 4), ReadNumber(reader, start + 5), genres);
        return tags.IsEmpty ? null : tags;
    }

    private static uint ReadNumber(SqliteDataReader reader, int column) => reader.IsDBNull(column) ? 0 : (uint)reader.GetInt64(column);

    private static string? BoundedTag(string? value) => value is { Length: <= 512 } ? value : null;

    public void Save(IEnumerable<DriveTrack> tracks) => Save(tracks, [], CancellationToken.None);

    public TrackChanges Save(IEnumerable<DriveTrack> tracks, IReadOnlyList<DriveFolder> folders, CancellationToken cancellationToken) =>
        Save(tracks, folders, [], cancellationToken);

    public TrackChanges SaveImport(IEnumerable<DriveTrack> tracks, IReadOnlyList<DriveFolderListing> listings,
        CancellationToken cancellationToken) => Save(tracks, listings.Select(listing => listing.Folder).ToArray(), listings, cancellationToken);

    private TrackChanges Save(IEnumerable<DriveTrack> tracks, IReadOnlyList<DriveFolder> folders,
        IReadOnlyList<DriveFolderListing> listings, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        var changes = SaveTracks(connection, transaction, tracks, cancellationToken);
        DateTimeOffset? scannedAt = listings.Count > 0 ? _clock.GetUtcNow() : null;
        SaveFolders(connection, transaction, folders, scannedAt, cancellationToken);
        SaveFolderMemberships(connection, transaction, listings, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        transaction.Commit();
        return changes;
    }

    public FolderRefreshChanges SaveFolderRefresh(IReadOnlyList<DriveFolderListing> listings, CancellationToken cancellationToken,
        IReadOnlyList<DriveFolder>? unavailableFolders = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        unavailableFolders ??= [];
        if (listings.Count == 0 && unavailableFolders.Count == 0)
        {
            return default;
        }

        using var connection = Open();
        // Hold the write lock while checking which folders are still tracked and applying their results.
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT 1 FROM drive_folders WHERE account_id = $account AND folder_id = $folder AND tracking_id = $tracking
            """;
        var account = command.Parameters.Add("$account", SqliteType.Text);
        var folderId = command.Parameters.Add("$folder", SqliteType.Text);
        var tracking = command.Parameters.Add("$tracking", SqliteType.Text);
        var checkedFolders = new List<DriveFolderListing>();
        var scanned = new List<DriveFolder>();
        var tracks = new List<DriveTrack>();
        foreach (var listing in listings)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var folder = listing.Folder;
            account.Value = folder.AccountId;
            folderId.Value = folder.FolderId;
            tracking.Value = folder.TrackingId;
            if (command.ExecuteScalar() is null)
            {
                continue;
            }

            checkedFolders.Add(listing);
            scanned.Add(folder);
            tracks.AddRange(listing.Tracks);
        }

        var changes = SaveTracks(connection, transaction, tracks.DistinctBy(track => track.Id), cancellationToken);
        var checkedAt = _clock.GetUtcNow();
        SaveFolders(connection, transaction, scanned, checkedAt, cancellationToken);
        SaveFolderMemberships(connection, transaction, checkedFolders, cancellationToken);

        command.CommandText = """
            UPDATE drive_folders SET last_unavailable_check_ms = $checkedAt
            WHERE account_id = $account AND folder_id = $folder AND tracking_id = $tracking
            """;
        command.Parameters.AddWithValue("$checkedAt", checkedAt.ToUnixTimeMilliseconds());
        int unavailable = 0;
        foreach (var folder in unavailableFolders)
        {
            cancellationToken.ThrowIfCancellationRequested();
            account.Value = folder.AccountId;
            folderId.Value = folder.FolderId;
            tracking.Value = folder.TrackingId;
            unavailable += command.ExecuteNonQuery();
        }

        cancellationToken.ThrowIfCancellationRequested();
        transaction.Commit();
        return new FolderRefreshChanges(checkedFolders.Count, changes, unavailable);
    }

    private static void SaveFolderMemberships(SqliteConnection connection, SqliteTransaction transaction,
        IReadOnlyList<DriveFolderListing> listings, CancellationToken cancellationToken)
    {
        foreach (var listing in listings)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var folder = listing.Folder;
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                SELECT f.tracking_id, m.file_id FROM drive_folders AS f
                LEFT JOIN drive_folder_tracks AS m
                    ON m.account_id = f.account_id AND m.folder_id = f.folder_id AND m.tracking_id = f.tracking_id
                WHERE f.account_id = $account AND f.folder_id = $folder
                """;
            command.Parameters.AddWithValue("$account", folder.AccountId);
            command.Parameters.AddWithValue("$folder", folder.FolderId);
            var existing = new HashSet<string>(StringComparer.Ordinal);
            string trackingId;
            using (var reader = command.ExecuteReader())
            {
                if (!reader.Read())
                {
                    continue;
                }
                trackingId = reader.GetString(0);
                do
                {
                    if (!reader.IsDBNull(1))
                    {
                        existing.Add(reader.GetString(1));
                    }
                }
                while (reader.Read());
            }

            var members = listing.Tracks.Where(track => track.AccountId == folder.AccountId)
                .Select(track => track.FileId).ToHashSet(StringComparer.Ordinal);
            if (existing.SetEquals(members))
            {
                continue;
            }
            command.Parameters.AddWithValue("$tracking", trackingId);
            command.CommandText = "DELETE FROM drive_folder_tracks WHERE account_id = $account AND folder_id = $folder AND tracking_id = $tracking";
            command.ExecuteNonQuery();
            command.CommandText = "INSERT INTO drive_folder_tracks (account_id, folder_id, tracking_id, file_id) VALUES ($account, $folder, $tracking, $file)";
            var fileId = command.Parameters.Add("$file", SqliteType.Text);
            foreach (string member in members)
            {
                cancellationToken.ThrowIfCancellationRequested();
                fileId.Value = member;
                command.ExecuteNonQuery();
            }
        }
    }

    private static TrackChanges SaveTracks(SqliteConnection connection, SqliteTransaction transaction,
        IEnumerable<DriveTrack> tracks, CancellationToken cancellationToken)
    {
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

        return new TrackChanges(added, updated);
    }

    private static void SaveFolders(SqliteConnection connection, SqliteTransaction transaction, IReadOnlyList<DriveFolder> folders,
        DateTimeOffset? scannedAt, CancellationToken cancellationToken)
    {
        if (folders.Count == 0)
        {
            return;
        }

        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO drive_folders (account_id, folder_id, name, tracking_id, last_successful_scan_ms)
            VALUES ($account, $folder, $name, lower(hex(randomblob(16))), $scannedAt)
            ON CONFLICT (account_id, folder_id) DO UPDATE SET name = excluded.name,
                last_successful_scan_ms = COALESCE(excluded.last_successful_scan_ms, drive_folders.last_successful_scan_ms),
                last_unavailable_check_ms = CASE WHEN $scannedAt IS NULL THEN drive_folders.last_unavailable_check_ms END
            WHERE drive_folders.name IS NOT excluded.name OR
                ($scannedAt IS NOT NULL AND (drive_folders.last_successful_scan_ms IS NOT $scannedAt OR
                    drive_folders.last_unavailable_check_ms IS NOT NULL))
            """;
        var account = command.Parameters.Add("$account", SqliteType.Text);
        var id = command.Parameters.Add("$folder", SqliteType.Text);
        var name = command.Parameters.Add("$name", SqliteType.Text);
        command.Parameters.Add("$scannedAt", SqliteType.Integer).Value = (object?)scannedAt?.ToUnixTimeMilliseconds() ?? DBNull.Value;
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
                    tracking_id TEXT NOT NULL DEFAULT '',
                    last_successful_scan_ms INTEGER,
                    last_unavailable_check_ms INTEGER,
                    PRIMARY KEY (account_id, folder_id)
                );
                CREATE TABLE IF NOT EXISTS drive_folder_tracks (
                    account_id TEXT NOT NULL, folder_id TEXT NOT NULL, tracking_id TEXT NOT NULL, file_id TEXT NOT NULL,
                    PRIMARY KEY (account_id, folder_id, tracking_id, file_id)
                );
                CREATE TABLE IF NOT EXISTS drive_startup_folder_refresh (
                    account_id TEXT NOT NULL PRIMARY KEY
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
                CREATE TABLE IF NOT EXISTS drive_audio_format (
                    account_id TEXT NOT NULL, file_id TEXT NOT NULL, revision TEXT NOT NULL,
                    bits INTEGER NOT NULL, rate INTEGER NOT NULL, duration_ticks INTEGER,
                    PRIMARY KEY (account_id, file_id)
                );
                CREATE TABLE IF NOT EXISTS drive_genre_tags (
                    account_id TEXT NOT NULL, file_id TEXT NOT NULL, revision TEXT NOT NULL, genres TEXT,
                    PRIMARY KEY (account_id, file_id)
                );
                """;
            command.ExecuteNonQuery();
            EnsureFolderColumn(connection, "tracking_id", "ALTER TABLE drive_folders ADD COLUMN tracking_id TEXT NOT NULL DEFAULT ''");
            EnsureFolderColumn(connection, "last_successful_scan_ms", "ALTER TABLE drive_folders ADD COLUMN last_successful_scan_ms INTEGER");
            EnsureFolderColumn(connection, "last_unavailable_check_ms", "ALTER TABLE drive_folders ADD COLUMN last_unavailable_check_ms INTEGER");
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static void EnsureFolderColumn(SqliteConnection connection, string column, string addColumn)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM pragma_table_info('drive_folders') WHERE name = $column";
        command.Parameters.AddWithValue("$column", column);
        if (command.ExecuteScalar() is not null)
        {
            return;
        }

        using var transaction = connection.BeginTransaction(deferred: false);
        command.Transaction = transaction;
        if (command.ExecuteScalar() is null)
        {
            command.CommandText = addColumn;
            command.Parameters.Clear();
            command.ExecuteNonQuery();
        }
        transaction.Commit();
    }
}
