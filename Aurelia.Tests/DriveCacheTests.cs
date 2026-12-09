using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Aurelia.App;
using Aurelia.App.Drive;
using Xunit;

namespace Aurelia.Tests;

public sealed class DriveCacheTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("Aurelia.Tests.");
    private readonly byte[] _audio = CreateFlacPayload();
    private readonly IProgress<double> _progress = new Progress<double>();

    private string CachePath => Path.Combine(_directory.FullName, "cache");
    private string LibraryPath => Path.Combine(_directory.FullName, "library.db");

    [Fact]
    public async Task DownloadsIntoChosenFolderWithoutUsingCacheOrOverwritingOtherMusic()
    {
        var track = Track("export") with { Name = "../CON.flac" };
        string folder = _directory.CreateSubdirectory("Music").FullName;
        string conflict = Path.Combine(folder, "_CON.flac");
        File.WriteAllText(conflict, "existing music");
        using var transport = new GroupDownloadHttp(_audio, [track]);
        using var http = new HttpClient(transport);
        var playback = CreateGroupPlayback(new DriveCache(CachePath, maxBytes: 1), http, [track]);

        string saved = await playback.DownloadToFolderAsync(track, folder, _progress, CancellationToken.None);
        string repeated = await playback.DownloadToFolderAsync(track, folder, _progress, CancellationToken.None);

        Assert.Equal(Path.Combine(folder, "_CON (2).flac"), saved);
        Assert.Equal(saved, repeated);
        Assert.Equal(_audio, File.ReadAllBytes(saved));
        Assert.Equal("existing music", File.ReadAllText(conflict));
        Assert.False(Directory.Exists(CachePath));
        Assert.Empty(Directory.EnumerateFiles(folder, "*.part"));
        Assert.Contains(LocalMusicFolder.Read(folder), entry => entry.Path == saved);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CancelledOrUnverifiedDriveFileIsNeverPublished(bool cancelDuringTransfer)
    {
        var track = Track("export");
        if (!cancelDuringTransfer) track = track with { Md5 = new string('1', 32) };
        string folder = _directory.CreateSubdirectory("Music").FullName;
        using var transport = new GroupDownloadHttp(_audio, [track]);
        using var http = new HttpClient(transport);
        using var cancellation = new CancellationTokenSource();
        var progress = new InlineProgress<double>(percent =>
        {
            if (cancelDuringTransfer && percent > 0) cancellation.Cancel();
        });
        var playback = CreateGroupPlayback(new DriveCache(CachePath), http, [track]);

        Task<string> Download() => playback.DownloadToFolderAsync(track, folder, progress, cancellation.Token);
        if (cancelDuringTransfer) await Assert.ThrowsAnyAsync<OperationCanceledException>(Download);
        else await Assert.ThrowsAsync<DriveException>(Download);
        Assert.Empty(Directory.EnumerateFileSystemEntries(folder));
    }

    [Fact]
    public async Task ReadingCoverMetadataKeepsTheCacheEvictionOrderAndAllowsCleanup()
    {
        var track = Track("cover");
        var cache = new DriveCache(CachePath);
        string path;
        using (var saved = await cache.GetAsync(track, RespondAsync, _progress, CancellationToken.None))
        {
            path = saved.Path;
        }
        File.SetLastWriteTimeUtc(path, new DateTime(2021, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var savedAt = File.GetLastWriteTimeUtc(path);
        using var read = Assert.IsType<FileStream>(cache.TryOpenMetadata(track));
        Assert.Equal(_audio[0], read.ReadByte());
        Assert.Equal(savedAt, File.GetLastWriteTimeUtc(path));
        Assert.Equal(0, cache.Clear().Bytes);
    }

    [Fact]
    public async Task RemovingAnAlbumPinReleasesAllItsCopiesForCleanupWithoutTouchingOtherPinsOrOpenAudio()
    {
        var first = Track("first");
        var second = Track("second");
        var otherAlbum = Track("third");
        var otherAccount = first with { AccountId = "other-account" };
        var cache = new DriveCache(CachePath);
        foreach (var track in new[] { first, second, otherAlbum, otherAccount })
        {
            using var copy = await cache.GetAsync(track, RespondAsync, _progress, CancellationToken.None, keepOffline: true);
        }
        var currentSecond = second with { Revision = "new-version" };
        var tags = new AudioFileTags(null, "Nghệ sĩ", "Album A");
        var library = new DriveLibraryFilter([new(first, tags), new(currentSecond, tags),
            new(otherAlbum, tags with { Album = "Album B" }), new(otherAccount, tags)]);
        var album = Assert.Single(library.Albums, item => item.Tracks.Count == 2);
        Assert.Single(library.Apply("first", album: album.Id));

        using var open = Assert.IsType<DriveCache.CachedTrack>(cache.TryOpen(first));
        cache.Unpin(album.Tracks, CancellationToken.None);
        var reopened = new DriveCache(CachePath);

        var remainingPins = reopened.ListPinnedTrackIds();
        Assert.Equal(2, remainingPins.Count);
        Assert.Contains(otherAlbum.Id, remainingPins);
        Assert.Contains(otherAccount.Id, remainingPins);
        Assert.Equal(_audio.Length * 4, reopened.Measure().Bytes);
        Assert.Equal(_audio.Length * 3, reopened.Clear().Bytes);
        Assert.True(File.Exists(open.Path));
        Assert.Null(reopened.TryOpen(second));
    }

    [Fact]
    public async Task RemovingFolderPinsUsesTheConfirmedMembershipRegardlessOfFilters()
    {
        var visible = Track("visible");
        var hidden = Track("hidden");
        var addedLater = Track("added-later");
        var outside = Track("outside");
        var otherAccount = hidden with { AccountId = "other-account" };
        var folderId = new DriveFolderId(visible.AccountId, "folder");
        var library = new DriveLibraryFilter([new(visible), new(hidden), new(addedLater), new(outside), new(otherAccount)],
            [new(folderId, "Thư mục", new HashSet<DriveTrackId> { visible.Id, hidden.Id, addedLater.Id }, HasAccessWarning: true),
                new(new(otherAccount.AccountId, folderId.FolderId), "Thư mục", new HashSet<DriveTrackId> { otherAccount.Id },
                    HasAccessWarning: false)]);
        var folder = Assert.Single(library.Folders, option => option.Id == folderId);
        var cache = new DriveCache(CachePath);
        foreach (var track in new[] { visible, hidden, outside, otherAccount })
        {
            using var copy = await cache.GetAsync(track, RespondAsync, _progress, CancellationToken.None, keepOffline: true);
        }

        var pins = cache.ListPinnedTrackIds();
        Assert.Equal(visible, Assert.Single(library.Apply("visible", pins, folder: folderId)).Track);
        var confirmed = folder.GetPinnedTracks(pins).ToArray();
        Assert.Equal(new[] { visible, hidden }, confirmed);
        using (await cache.GetAsync(addedLater, RespondAsync, _progress, CancellationToken.None, keepOffline: true)) { }
        cache.Unpin(confirmed, CancellationToken.None);

        var reopened = new DriveCache(CachePath);
        var remaining = reopened.ListPinnedTrackIds();
        Assert.True(remaining.SetEquals([addedLater.Id, outside.Id, otherAccount.Id]));
        Assert.Equal(addedLater, Assert.Single(library.Apply("", remaining, folder: folderId)).Track);
        Assert.Equal(3, library.Apply("", folder: folderId).Count);
        Assert.Equal(5 * _audio.Length, reopened.Measure().Bytes);
        Assert.Equal(3 * _audio.Length, reopened.Clear().Bytes);
    }

    [Fact]
    public async Task CancellingAlbumUnpinBeforeItStartsKeepsTheCopiesPinned()
    {
        var track = Track("saved");
        var cache = new DriveCache(CachePath);
        using (await cache.GetAsync(track, RespondAsync, _progress, CancellationToken.None, keepOffline: true)) { }

        Assert.Throws<OperationCanceledException>(() => cache.Unpin([track], new CancellationToken(canceled: true)));

        Assert.Equal(track, cache.GetPinnedTrack(track));
    }

    [Fact]
    public async Task ReopenedLibraryAndCacheReuseTheDownloadedTrack()
    {
        var track = Track("track");
        new DriveLibrary(LibraryPath).Save([track]);
        var cache = new DriveCache(CachePath);
        string path;
        using (var downloaded = await DownloadAsync(cache, track))
        {
            path = downloaded.Path;
        }

        var saved = Assert.Single(new DriveLibrary(LibraryPath).List()).Track;
        Assert.Equal(track, saved);
        var reopened = new DriveCache(CachePath);
        using var online = await reopened.GetAsync(saved, UnexpectedDownload, _progress, CancellationToken.None);
        using var offline = reopened.TryOpen(saved);

        Assert.Equal(path, online.Path);
        Assert.Equal(path, offline?.Path);
        Assert.Equal(_audio, File.ReadAllBytes(path));
        Assert.Null(reopened.TryOpen(saved with { Revision = "new-revision" }));
        Assert.Null(reopened.TryOpen(saved with { AccountId = "other-account" }));
    }

    [Fact]
    public async Task FullCacheEvictsTheLeastRecentlyUsedTrack()
    {
        var cache = new DriveCache(CachePath, maxBytes: _audio.Length * 2);
        var first = Track("first");
        var second = Track("second");
        var third = Track("third");
        string firstPath;
        using (var file = await DownloadAsync(cache, first))
        {
            firstPath = file.Path;
        }

        string secondPath;
        using (var file = await DownloadAsync(cache, second))
        {
            secondPath = file.Path;
        }

        var olderTime = DateTime.UtcNow.AddHours(-2);
        File.SetLastWriteTimeUtc(firstPath, olderTime);
        File.SetLastWriteTimeUtc(secondPath, olderTime.AddHours(1));
        using (var reopened = cache.TryOpen(first))
        {
            Assert.NotNull(reopened);
        }

        using var added = await DownloadAsync(cache, third);
        Assert.True(File.Exists(firstPath));
        Assert.False(File.Exists(secondPath));
        Assert.Equal(_audio.Length * 2, cache.Measure().Bytes);
    }

    [Fact]
    public async Task OfflineCopySurvivesReopeningAndCacheCleanupUntilUnpinned()
    {
        var track = Track("offline");
        var cache = new DriveCache(CachePath);
        using (await cache.GetAsync(track, RespondAsync, _progress, CancellationToken.None, keepOffline: true)) { }
        using (await DownloadAsync(cache, Track("temporary"))) { }

        var reopened = new DriveCache(CachePath);
        Assert.Equal(track, reopened.GetPinnedTrack(track));
        Assert.Equal(track.Id, Assert.Single(reopened.ListPinnedTrackIds()));
        Assert.Null(reopened.GetPinnedTrack(track with { AccountId = "other-account" }));
        var remaining = reopened.Clear();
        Assert.Equal(_audio.Length, remaining.Bytes);
        Assert.Equal(_audio.Length, remaining.PinnedBytes);

        reopened.Unpin(track);
        Assert.Null(reopened.GetPinnedTrack(track));
        Assert.Empty(reopened.ListPinnedTrackIds());
        Assert.Equal(0, reopened.Clear().Bytes);
    }

    [Fact]
    public async Task PinsAnExistingCopyWithoutReplacingItAndProtectsItFromEviction()
    {
        var first = Track("first");
        var second = Track("second");
        var cache = new DriveCache(CachePath, maxBytes: _audio.Length * 2);
        using (await DownloadAsync(cache, first)) { }
        using (var retained = cache.TryPinExisting(first, CancellationToken.None))
        {
            Assert.NotNull(retained);
        }
        using (await DownloadAsync(cache, second)) { }
        using (await DownloadAsync(cache, Track("third"))) { }

        using var offline = cache.TryOpen(first);
        Assert.NotNull(offline);
        Assert.Null(cache.TryOpen(second));
        Assert.Equal(_audio.Length, cache.Measure().PinnedBytes);
    }

    [Fact]
    public async Task PinListingReflectsAnIncompleteCopyAndTheSameRevisionAfterRepair()
    {
        var track = Track("offline");
        var cache = new DriveCache(CachePath);
        string path;
        using (var downloaded = await cache.GetAsync(track, RespondAsync, _progress, CancellationToken.None, keepOffline: true))
        {
            path = downloaded.Path;
        }

        File.WriteAllBytes(path, [0]);
        Assert.Empty(cache.ListPinnedTrackIds());

        using var repaired = await DownloadAsync(cache, track);
        Assert.Equal(track.Id, Assert.Single(cache.ListPinnedTrackIds()));
    }

    [Fact]
    public async Task AFullCacheCannotEvictAnOfflineCopyToDownloadAnotherSong()
    {
        var cache = new DriveCache(CachePath, maxBytes: _audio.Length);
        var saved = Track("offline");
        using (await cache.GetAsync(saved, RespondAsync, _progress, CancellationToken.None, keepOffline: true)) { }

        await Assert.ThrowsAsync<DriveException>(() =>
            cache.GetAsync(Track("new"), UnexpectedDownload, _progress, CancellationToken.None, keepOffline: true));

        Assert.Equal(saved, cache.GetPinnedTrack(saved));
        Assert.Equal(_audio.Length, cache.Measure().Bytes);
    }

    [Fact]
    public async Task LeavesTemporaryCopiesIntactWhenPinnedBytesAlonePreventTheDownload()
    {
        var cache = new DriveCache(CachePath, maxBytes: _audio.Length * 2);
        var pinned = Track("offline");
        var temporary = Track("temporary");
        using (await cache.GetAsync(pinned, RespondAsync, _progress, CancellationToken.None, keepOffline: true)) { }
        using (await DownloadAsync(cache, temporary)) { }

        var tooLargeWithPins = Track("new") with { Size = _audio.Length + 1 };
        await Assert.ThrowsAsync<DriveException>(() =>
            cache.GetAsync(tooLargeWithPins, UnexpectedDownload, _progress, CancellationToken.None, keepOffline: true));

        using var cached = cache.TryOpen(temporary);
        Assert.NotNull(cached);
    }

    [Fact]
    public async Task PinFollowsOnlyACompletedDownloadOfTheNewRevision()
    {
        var cache = new DriveCache(CachePath);
        var previous = Track("offline");
        var newest = previous with { Revision = "updated", Name = "Renamed.flac" };
        using (await cache.GetAsync(previous, RespondAsync, _progress, CancellationToken.None, keepOffline: true)) { }
        using var cancel = new CancellationTokenSource();
        var stop = new InlineProgress<double>(percent => { if (percent > 0) cancel.Cancel(); });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            cache.GetAsync(newest, RespondAsync, stop, cancel.Token));
        Assert.Equal(previous, cache.GetPinnedTrack(newest));
        Assert.Null(cache.TryOpen(newest));

        using (await DownloadAsync(cache, newest)) { }
        Assert.Equal(newest, cache.GetPinnedTrack(newest));
        Assert.Equal(_audio.Length, cache.Clear().Bytes);
        Assert.Null(cache.TryOpen(previous));
    }

    [Fact]
    public async Task ReadingPinsInAnotherCacheInstanceDoesNotInterruptRevisionUpdates()
    {
        var first = Track("offline");
        var cache = new DriveCache(CachePath);
        using (await cache.GetAsync(first, RespondAsync, _progress, CancellationToken.None, keepOffline: true)) { }
        var reader = new DriveCache(CachePath);
        using var done = new CancellationTokenSource();
        var reading = Task.Run(async () =>
        {
            do
            {
                Assert.NotNull(reader.GetPinnedTrack(first));
                await Task.Delay(2);
            }
            while (!done.IsCancellationRequested);
        });

        var current = first;
        try
        {
            for (int revision = 1; revision <= 8; revision++)
            {
                current = first with { Revision = revision.ToString(CultureInfo.InvariantCulture) };
                using var file = await DownloadAsync(cache, current);
            }
        }
        finally
        {
            done.Cancel();
            await reading;
        }

        Assert.Equal(current, reader.GetPinnedTrack(first));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task AnOlderPinnedVersionRespectsTheRecordedOfflineAccessBlock(bool blocked, bool failAfterMetadata)
    {
        var saved = Track("offline");
        var latest = saved with { Revision = "new-version" };
        var cache = new DriveCache(CachePath);
        using (await cache.GetAsync(saved, RespondAsync, _progress, CancellationToken.None, keepOffline: true)) { }
        var library = new DriveLibrary(LibraryPath);
        library.Save([latest]);
        library.SetOfflineBlocked(latest, blocked);
        string credentials = Path.Combine(_directory.FullName, "test-oauth.json");
        File.WriteAllText(credentials, """{"installed":{"client_id":"test-client"}}""");
        var connection = new DriveConnectionStore(Path.Combine(_directory.FullName, "connection.bin"));
        connection.Save(new DriveConnection("test-client", saved.AccountId, "test-refresh"));
        using var http = new HttpClient(new OfflineHttp(failAfterMetadata ? latest : null));
        var playback = new DrivePlayback(new DriveClient(credentials, connection, http), library, new DriveCache(CachePath));

        int downloadStarts = 0;
        Task<DrivePlayback.PreparedTrack> attempt = playback.PrepareAsync(latest,
            _ => downloadStarts++, _progress, CancellationToken.None);
        if (blocked)
        {
            await Assert.ThrowsAsync<DriveException>(() => attempt);
            Assert.Equal(failAfterMetadata ? 1 : 0, downloadStarts);
            return;
        }

        var result = await attempt;
        using var file = result.File;
        Assert.Equal(failAfterMetadata ? 1 : 0, downloadStarts);
        Assert.True(result.Offline);
        Assert.Equal(saved, result.Track);
        Assert.Equal(_audio, File.ReadAllBytes(file.Path));
    }

    [Fact]
    public async Task KeepingAnAlbumReusesTheCacheAndContinuesPastAFileThatLostAccess()
    {
        var cached = Track("cached");
        var unavailable = Track("missing");
        var later = Track("later");
        var cache = new DriveCache(CachePath);
        using (await DownloadAsync(cache, cached)) { }
        using var handler = new GroupDownloadHttp(_audio, [cached, later]);
        using var http = new HttpClient(handler);
        var playback = CreateGroupPlayback(cache, http, [cached, unavailable, later]);
        var progress = new List<double>();

        var result = await playback.KeepTracksOfflineAsync([cached, unavailable, later], (_, _) => { },
            new InlineProgress<double>(progress.Add), CancellationToken.None);

        Assert.Equal(2, result.Saved);
        Assert.Equal(1, result.Unavailable);
        Assert.Equal(unavailable.Name, result.FirstUnavailable);
        Assert.Equal([later.FileId], handler.Downloads);
        Assert.Equal(100, progress[^1]);
        var reopened = new DriveCache(CachePath);
        Assert.Equal(cached, reopened.GetPinnedTrack(cached));
        Assert.Equal(later, reopened.GetPinnedTrack(later));
        Assert.Null(reopened.GetPinnedTrack(unavailable));
        Assert.Null(new DriveLibrary(LibraryPath).FindOfflineTrack(unavailable));
    }

    [Fact]
    public async Task KeepingAFolderUsesItsFullSavedMembershipRegardlessOfLibraryFilters()
    {
        var first = Track("01-first");
        var second = Track("02-second");
        var otherAccount = first with { AccountId = "other-account" };
        var standalone = Track("03-standalone");
        var folderId = new DriveFolderId(first.AccountId, "folder");
        var filter = new DriveLibraryFilter([new(first, new(null, "Ca sĩ", "Album thử")), new(otherAccount), new(second), new(standalone)],
            [new(folderId, "Thư mục", new HashSet<DriveTrackId> { second.Id, first.Id }, HasAccessWarning: true),
                new(new(otherAccount.AccountId, folderId.FolderId), "Thư mục", new HashSet<DriveTrackId> { otherAccount.Id },
                    HasAccessWarning: false)]);
        var folder = Assert.Single(filter.Folders, option => option.Id == folderId);
        var album = Assert.Single(filter.Albums);
        var cache = new DriveCache(CachePath);
        using (await DownloadAsync(cache, first)) { }
        using var handler = new GroupDownloadHttp(_audio, [first, second, standalone]);
        using var http = new HttpClient(handler);
        var playback = CreateGroupPlayback(cache, http, [first, second, standalone, otherAccount]);
        var prepared = new List<DriveTrack>();

        Assert.Equal(first, Assert.Single(filter.Apply("first", folder: folderId)).Track);
        Assert.Empty(filter.Apply("first", cache.ListPinnedTrackIds(), album.Id, folderId));
        var result = await playback.KeepTracksOfflineAsync(folder.Tracks, (_, track) => prepared.Add(track),
            _progress, CancellationToken.None);

        Assert.Equal(2, result.Saved);
        Assert.Equal(new[] { first, second }, prepared);
        Assert.Equal([second.FileId], handler.Downloads);
        var reopened = new DriveCache(CachePath);
        Assert.Equal(2, filter.Apply("", reopened.ListPinnedTrackIds(), folder: folderId).Count);
        Assert.Null(reopened.GetPinnedTrack(standalone));
        Assert.Null(reopened.GetPinnedTrack(otherAccount));
    }

    [Fact]
    public async Task CancellingAnAlbumKeepsFinishedTracksAndRetryOnlyDownloadsTheMissingTrack()
    {
        var first = Track("first");
        var second = Track("second");
        var cache = new DriveCache(CachePath);
        using var handler = new GroupDownloadHttp(_audio, [first, second]);
        using var http = new HttpClient(handler);
        var playback = CreateGroupPlayback(cache, http, [first, second]);
        using var cancellation = new CancellationTokenSource();
        var cancelDuringSecond = new InlineProgress<double>(percent =>
        {
            if (percent is > 50 and < 100)
            {
                cancellation.Cancel();
            }
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => playback.KeepTracksOfflineAsync([first, second],
            (_, _) => { }, cancelDuringSecond, cancellation.Token));
        Assert.Equal(first, cache.GetPinnedTrack(first));
        Assert.Null(cache.GetPinnedTrack(second));
        Assert.Empty(Directory.EnumerateFiles(CachePath, "*.part"));

        handler.Downloads.Clear();
        var retried = await playback.KeepTracksOfflineAsync([first, second], (_, _) => { }, _progress, CancellationToken.None);
        Assert.Equal(2, retried.Saved);
        Assert.Equal([second.FileId], handler.Downloads);
        Assert.Equal(second, cache.GetPinnedTrack(second));
    }

    [Fact]
    public async Task AnAlbumThatExceedsTheCacheBudgetKeepsTheTracksAlreadySaved()
    {
        var first = Track("first");
        var second = Track("second");
        var cache = new DriveCache(CachePath, maxBytes: _audio.Length);
        using var handler = new GroupDownloadHttp(_audio, [first, second]);
        using var http = new HttpClient(handler);
        var playback = CreateGroupPlayback(cache, http, [first, second]);

        var error = await Assert.ThrowsAsync<DriveException>(() => playback.KeepTracksOfflineAsync([first, second],
            (_, _) => { }, _progress, CancellationToken.None));

        Assert.Contains("Bộ nhớ đệm đang đầy", error.Message);
        Assert.Equal([first.FileId], handler.Downloads);
        Assert.Equal(first, cache.GetPinnedTrack(first));
        Assert.Null(cache.GetPinnedTrack(second));
        Assert.Equal(_audio.Length, cache.Measure().Bytes);
    }

    [Fact]
    public async Task CacheFullOfOpenFilesRejectsAnotherDownloadAndKeepsTheOpenFile()
    {
        var cache = new DriveCache(CachePath, maxBytes: _audio.Length);
        var first = Track("first");
        using (var pinned = await DownloadAsync(cache, first))
        {
            var exception = await Assert.ThrowsAsync<DriveException>(() =>
                cache.GetAsync(Track("second"), UnexpectedDownload, _progress, CancellationToken.None));

            Assert.Contains("Bộ nhớ đệm đang đầy", exception.Message);
            Assert.Equal(_audio.Length, cache.Clear().Bytes);
            Assert.True(File.Exists(pinned.Path));
        }

        Assert.Equal(0, cache.Clear().Bytes);
        Assert.Null(cache.TryOpen(first));
    }

    [Fact]
    public async Task CancelledDownloadIsRemovedAndCanBeRetried()
    {
        var cache = new DriveCache(CachePath);
        var track = Track("track");
        using var cancellation = new CancellationTokenSource();
        var cancelDuringTransfer = new InlineProgress<double>(percent =>
        {
            if (percent is > 0 and < 100)
            {
                cancellation.Cancel();
            }
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            cache.GetAsync(track, RespondAsync, cancelDuringTransfer, cancellation.Token));

        Assert.Empty(Directory.EnumerateFiles(CachePath, "*.part"));
        Assert.Null(cache.TryOpen(track));
        Assert.Equal(0, cache.Measure().Bytes);
        using var retried = await DownloadAsync(cache, track);
        Assert.Equal(_audio, File.ReadAllBytes(retried.Path));
    }

    private DrivePlayback CreateGroupPlayback(DriveCache cache, HttpClient http, DriveTrack[] tracks)
    {
        var library = new DriveLibrary(LibraryPath);
        library.Save(tracks);
        string credentials = Path.Combine(_directory.FullName, "test-oauth.json");
        File.WriteAllText(credentials, """{"installed":{"client_id":"test-client"}}""");
        var connection = new DriveConnectionStore(Path.Combine(_directory.FullName, "connection.bin"));
        connection.Save(new DriveConnection("test-client", tracks[0].AccountId, "test-refresh"));
        return new DrivePlayback(new DriveClient(credentials, connection, http), library, cache);
    }

    private DriveTrack Track(string id)
    {
        string checksum = Convert.ToHexString(MD5.HashData(_audio));
        return new DriveTrack("account", id, id + ".flac", _audio.Length, checksum, checksum);
    }

    private Task<DriveCache.CachedTrack> DownloadAsync(DriveCache cache, DriveTrack track) =>
        cache.GetAsync(track, RespondAsync, _progress, CancellationToken.None);

    private Task<HttpResponseMessage> RespondAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(_audio) });
    }

    private static Task<HttpResponseMessage> UnexpectedDownload(CancellationToken _) =>
        throw new InvalidOperationException("The cache should not request another download.");

    private static byte[] CreateFlacPayload()
    {
        // The cache checks the STREAMINFO header and checksum. It does not decode audio frames.
        var bytes = new byte[128 * 1024];
        "fLaC"u8.CopyTo(bytes);
        bytes[4] = 0x80;
        bytes[7] = 34;
        uint fields = (96000u << 12) | (1u << 9) | (23u << 4);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(18), fields);
        return bytes;
    }

    public void Dispose() => _directory.Delete(recursive: true);

    private sealed class GroupDownloadHttp(byte[] audio, DriveTrack[] available) : HttpMessageHandler
    {
        public List<string> Downloads { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var uri = request.RequestUri!;
            if (uri.Host == "oauth2.googleapis.com")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    { Content = JsonContent.Create(new { access_token = "test-token", expires_in = 3600 }) });
            }

            var track = available.SingleOrDefault(track => uri.Segments[^1] == track.FileId);
            if (track is null)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }
            if (uri.Query.Contains("alt=media", StringComparison.Ordinal))
            {
                Downloads.Add(track.FileId);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(audio) });
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { name = track.Name, size = track.Size.ToString(CultureInfo.InvariantCulture),
                    md5Checksum = track.Md5, capabilities = new { canDownload = true } })
            });
        }
    }

    private sealed class OfflineHttp(DriveTrack? availableMetadata) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (availableMetadata is { } track && request.RequestUri is { } uri)
            {
                if (uri.Host == "oauth2.googleapis.com")
                {
                    return Json(new { access_token = "test-token", expires_in = 3600 });
                }

                if (!uri.Query.Contains("alt=media", StringComparison.Ordinal))
                {
                    return Json(new { name = track.Name, size = track.Size.ToString(CultureInfo.InvariantCulture),
                        version = track.Revision, capabilities = new { canDownload = true } });
                }
            }

            throw new HttpRequestException(HttpRequestError.ConnectionError, "No network in this test");
        }

        private static Task<HttpResponseMessage> Json(object data) => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(data) });
    }

    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
