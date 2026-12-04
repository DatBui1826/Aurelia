using System.Net;
using System.Net.Http.Json;
using Aurelia.App;
using Aurelia.App.Drive;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Aurelia.Tests;

public sealed class DriveFolderImportTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("Aurelia.FolderImport.");

    [Fact]
    public void ATrackedFolderWithAnAccessWarningStillHasALinkToItsOwnDriveId()
    {
        string database = Path.Combine(_directory.FullName, "library.db");
        var library = new DriveLibrary(database);
        var first = new DriveFolder("account", "1A_bc-01", "Nhạc");
        var second = new DriveFolder("account", "1A_bc-02", "Nhạc");
        library.SaveImport([], [new(first, []), new(second, [])], CancellationToken.None);
        var tracked = Assert.Single(library.ListFolders(first.AccountId), folder => folder.FolderId == first.FolderId);
        library.SaveFolderRefresh([], CancellationToken.None, [tracked]);

        var snapshot = new DriveLibrary(database).ListFolders(first.AccountId);
        var warned = Assert.Single(snapshot, folder => folder.LastUnavailableCheckUtc.HasValue);
        var other = Assert.Single(snapshot, folder => folder.LastUnavailableCheckUtc is null);

        Assert.Equal("https://drive.google.com/drive/folders/1A_bc-01", warned.BrowserUri?.AbsoluteUri);
        Assert.Equal("https://drive.google.com/drive/folders/1A_bc-02", other.BrowserUri?.AbsoluteUri);
    }

    [Theory]
    [InlineData("")]
    [InlineData("..")]
    [InlineData("id/other")]
    [InlineData("id%2fother")]
    [InlineData("id?other=1")]
    [InlineData("https://example.test/")]
    public void AnInvalidFolderIdCannotBeUsedAsABrowserLink(string id)
    {
        Assert.Null(new DriveFolder("account", id, "Tên thư mục").BrowserUri);
    }

    [Fact]
    public async Task RetryingWarningsOnlyReadsFoldersStillMarkedFromTheSameAccountAndTrackingGeneration()
    {
        const string accountId = "test-account";
        string database = Path.Combine(_directory.FullName, "library.db");
        var library = new DriveLibrary(database);
        var recovered = new DriveFolder(accountId, "recovered", "Có quyền trở lại");
        var denied = new DriveFolder(accountId, "denied", "Chưa có quyền");
        var replaced = new DriveFolder(accountId, "replaced", "Đã theo dõi lại");
        var healed = new DriveFolder(accountId, "healed", "Đã cập nhật ở cửa sổ khác");
        var newWarning = new DriveFolder(accountId, "new-warning", "Cảnh báo mới");
        var otherAccount = recovered with { AccountId = "other-account" };
        var track = new DriveTrack(accountId, "existing", "Bài cũ.flac", 100, "1", null);
        library.SaveImport([track], [new(recovered, []), new(denied, [track]), new(replaced, []), new(healed, []),
            new(newWarning, []), new(otherAccount, [])], CancellationToken.None);
        var before = library.ListFolders(accountId).ToDictionary(folder => folder.FolderId);
        library.SaveFolderRefresh([], CancellationToken.None,
            [before[recovered.FolderId], before[denied.FolderId], before[replaced.FolderId], before[healed.FolderId],
                Assert.Single(library.ListFolders(otherAccount.AccountId))]);

        var reopened = new DriveLibrary(database);
        var snapshot = reopened.ListFolders(accountId);
        Assert.True(reopened.ForgetFolder(before[replaced.FolderId]));
        reopened.SaveImport([], [new(replaced, [])], CancellationToken.None);
        var trackedAgain = Assert.Single(reopened.ListFolders(accountId), folder => folder.FolderId == replaced.FolderId);
        reopened.SaveFolderRefresh([new(before[healed.FolderId], [])], CancellationToken.None, [trackedAgain, before[newWarning.FolderId]]);
        var toRetry = reopened.ListFoldersToRetry(accountId, snapshot);

        Assert.Equal(new[] { recovered.FolderId, denied.FolderId }.Order(), toRetry.Select(folder => folder.FolderId).Order());
        Assert.All(toRetry, folder => Assert.Equal(accountId, folder.AccountId));
        Assert.Empty(reopened.ListFoldersToRetry(otherAccount.AccountId, snapshot));
        var filteredWarnings = DriveLibraryFilter.SearchFolders(snapshot, denied.FolderId, onlyWarnings: true);
        Assert.Equal(denied.FolderId, Assert.Single(reopened.ListFoldersToRetry(accountId, filteredWarnings)).FolderId);
        var filteredStaleWarnings = DriveLibraryFilter.SearchFolders(snapshot, replaced.FolderId, onlyWarnings: true);
        Assert.Empty(reopened.ListFoldersToRetry(accountId, filteredStaleWarnings));
        var requested = new List<string>();
        using var http = new HttpClient(new DriveHttp(uri =>
        {
            requested.Add(uri.AbsolutePath);
            return uri.AbsolutePath switch
            {
                "/drive/v3/files/recovered" => Folder(recovered.Name),
                "/drive/v3/files/denied" => new HttpResponseMessage(HttpStatusCode.NotFound),
                "/drive/v3/files" when QueryHelpers.ParseQuery(uri.Query)["q"] == "'recovered' in parents and trashed = false" =>
                    Json(new { files = new[] { Flac("new", "Bài mới.flac") } }),
                var unexpected => throw new InvalidOperationException(unexpected)
            };
        }));
        var (client, store) = Client(http, "folder");
        store.Save(new DriveConnection("test-client", accountId, "test-refresh"));

        var result = await client.RefreshFoldersAsync(accountId, toRetry, new Progress<string>(), CancellationToken.None);
        var changes = reopened.SaveFolderRefresh(result.Folders, CancellationToken.None, result.UnavailableFolders);
        Assert.Equal(1, changes.Checked);
        Assert.Equal(1, changes.Tracks.Added);
        Assert.Equal(1, changes.Unavailable);
        Assert.Equal(new[] { "/drive/v3/files", "/drive/v3/files/denied", "/drive/v3/files/recovered" }, requested.Order());
        Assert.Equal(denied.FolderId, Assert.Single(reopened.ListFoldersToRetry(accountId, snapshot)).FolderId);
        Assert.Contains(reopened.List(), row => row.Track.Id == track.Id);
    }

    [Fact]
    public void LastSuccessfulFolderScanPersistsAndAdvancesEvenWhenNoTracksChange()
    {
        string database = Path.Combine(_directory.FullName, "library.db");
        var importTime = new DateTimeOffset(2026, 11, 20, 8, 0, 0, TimeSpan.Zero);
        var clock = new FolderClock(importTime);
        var library = new DriveLibrary(database, clock);
        var scanned = new DriveFolder("account", "selected", "Thư mục đã đọc");
        var unavailable = new DriveFolder("account", "unavailable", "Thư mục mất quyền");
        var otherAccount = scanned with { AccountId = "other" };
        library.Save([], [otherAccount], CancellationToken.None);
        library.SaveImport([], [new(scanned, []), new(unavailable, [])], CancellationToken.None);

        var reopened = new DriveLibrary(database, clock);
        var folders = reopened.ListFolders(scanned.AccountId);
        scanned = Assert.Single(folders, folder => folder.FolderId == scanned.FolderId);
        Assert.Equal(importTime, scanned.LastSuccessfulScanUtc);
        Assert.Null(Assert.Single(reopened.ListFolders(otherAccount.AccountId)).LastSuccessfulScanUtc);

        clock.UtcNow = importTime.AddHours(1);
        Assert.Equal(0, reopened.SaveFolderRefresh([], CancellationToken.None).Checked);
        Assert.Throws<OperationCanceledException>(() => reopened.SaveFolderRefresh([new(scanned, [])],
            new CancellationToken(canceled: true)));
        Assert.Equal(importTime, Assert.Single(reopened.ListFolders(scanned.AccountId), folder => folder.FolderId == scanned.FolderId).LastSuccessfulScanUtc);

        var result = reopened.SaveFolderRefresh([new(scanned, [])], CancellationToken.None);
        Assert.Equal(1, result.Checked);
        Assert.Equal(new DriveLibrary.TrackChanges(0, 0), result.Tracks);
        folders = new DriveLibrary(database).ListFolders(scanned.AccountId);
        Assert.Equal(clock.UtcNow, Assert.Single(folders, folder => folder.FolderId == scanned.FolderId).LastSuccessfulScanUtc);
        Assert.Equal(importTime, Assert.Single(folders, folder => folder.FolderId == unavailable.FolderId).LastSuccessfulScanUtc);
    }

    private sealed class FolderClock(DateTimeOffset initial) : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = initial;
        public override DateTimeOffset GetUtcNow() => UtcNow;
    }

    [Fact]
    public void StartupFolderRefreshRequiresOptInForTheSameAccountAndPersistsAcrossReopen()
    {
        string database = Path.Combine(_directory.FullName, "library.db");
        var library = new DriveLibrary(database);
        var first = new DriveFolder("account-a", "folder", "Thư mục A");
        var second = new DriveFolder("account-b", "folder", "Thư mục B");
        library.SaveImport([], [new(first, []), new(second, [])], CancellationToken.None);

        Assert.False(library.IsStartupFolderRefreshEnabled(first.AccountId));
        Assert.Empty(library.ListFolders(first.AccountId, startupRefreshOnly: true));
        library.SetStartupFolderRefreshEnabled(first.AccountId, enabled: true);
        library.SetStartupFolderRefreshEnabled("account-without-folders", enabled: true);

        var reopened = new DriveLibrary(database);
        Assert.True(reopened.IsStartupFolderRefreshEnabled(first.AccountId));
        Assert.Equal(first.AccountId, Assert.Single(reopened.ListFolders(first.AccountId, startupRefreshOnly: true)).AccountId);
        Assert.Empty(reopened.ListFolders(second.AccountId, startupRefreshOnly: true));
        Assert.Empty(reopened.ListFolders("account-without-folders", startupRefreshOnly: true));
        Assert.Single(reopened.ListFolders(second.AccountId));

        reopened.SetStartupFolderRefreshEnabled(first.AccountId, enabled: false);
        var disabled = new DriveLibrary(database);
        Assert.False(disabled.IsStartupFolderRefreshEnabled(first.AccountId));
        Assert.Empty(disabled.ListFolders(first.AccountId, startupRefreshOnly: true));
        Assert.Single(disabled.ListFolders(first.AccountId));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ImportsAuthorizedDirectFlacsAcrossPagesAndDeduplicatesExplicitSelections(bool canReadDrive)
    {
        using var http = new HttpClient(new DriveHttp(uri =>
        {
            if (uri.AbsolutePath == "/drive/v3/files/folder-1")
            {
                return Json(new { name = "Thư mục thử", mimeType = "application/vnd.google-apps.folder", driveId = "shared-drive",
                    capabilities = new { canListChildren = true, canReadDrive } });
            }
            if (uri.AbsolutePath == "/drive/v3/files/direct-1")
            {
                return Json(Flac("direct-1", "Một.flac"));
            }

            Assert.Equal("/drive/v3/files", uri.AbsolutePath);
            var query = QueryHelpers.ParseQuery(uri.Query);
            Assert.Equal("'folder-1' in parents and trashed = false", (string?)query["q"]);
            Assert.Equal("true", (string?)query["includeItemsFromAllDrives"]);
            Assert.Equal("true", (string?)query["supportsAllDrives"]);
            Assert.Equal(canReadDrive ? "drive" : "user", (string?)query["corpora"]);
            Assert.Equal(canReadDrive ? "shared-drive" : "", query.GetValueOrDefault("driveId").ToString());
            return query.GetValueOrDefault("pageToken").ToString() switch
            {
                "" => Json(new { nextPageToken = "a+/=", files = new[] { Flac("direct-1", "Một.flac"), Flac("wave", "Mẫu.wav"),
                    Flac("blocked", "Chặn.flac", canDownload: false), Flac("shortcut", "Liên kết.flac", mime: "application/vnd.google-apps.shortcut") } }),
                "a+/=" => Json(new { nextPageToken = "last", files = Array.Empty<object>() }),
                "last" => Json(new { files = new[] { Flac("last-1", "Cuối.FLAC") } }),
                var invalid => throw new InvalidOperationException($"Unexpected page token {invalid}")
            };
        }));
        var (client, _) = Client(http, "folder-1,direct-1");

        var imported = Assert.IsType<DriveClient.Import>(await client.ImportAsync(new Progress<string>(), CancellationToken.None));

        Assert.Equal(new[] { "direct-1", "last-1" }, imported.Tracks.Select(track => track.FileId));
        Assert.All(imported.Tracks, track => Assert.Equal("test-account", track.AccountId));
        Assert.Single(imported.Folders);
        Assert.Equal(0, imported.EmptyFolders);
        Assert.Equal(0, imported.Skipped);
    }

    [Fact]
    public async Task ReportsAnEmptyFolderAndContinuesAfterASelectionLosesAccess()
    {
        using var http = new HttpClient(new DriveHttp(uri => uri.AbsolutePath switch
        {
            "/drive/v3/files/empty" => Json(new { name = "Trống", mimeType = "application/vnd.google-apps.folder",
                capabilities = new { canListChildren = true } }),
            "/drive/v3/files/restricted" => Json(new { name = "Hạn chế", mimeType = "application/vnd.google-apps.folder",
                capabilities = new { canListChildren = false } }),
            "/drive/v3/files" when QueryHelpers.ParseQuery(uri.Query)["q"] == "'empty' in parents and trashed = false" =>
                Json(new { files = Array.Empty<object>() }),
            "/drive/v3/files/missing" => new HttpResponseMessage(HttpStatusCode.NotFound),
            "/drive/v3/files/last" => Json(Flac("last", "Cuối.flac")),
            var unexpected => throw new InvalidOperationException(unexpected)
        }));
        var (client, store) = Client(http, "empty,restricted,missing,last");

        var imported = Assert.IsType<DriveClient.Import>(await client.ImportAsync(new Progress<string>(), CancellationToken.None));

        Assert.Equal("last", Assert.Single(imported.Tracks).FileId);
        Assert.Single(imported.Folders);
        Assert.Equal(1, imported.EmptyFolders);
        Assert.Equal(2, imported.Skipped);
        Assert.Equal("test-account", store.Read()?.AccountId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnIncompleteFolderImportLeavesThePreviousConnectionIntact(bool incompleteSearch)
    {
        using var http = new HttpClient(new DriveHttp(uri => uri.AbsolutePath switch
        {
            "/drive/v3/files/folder" => Json(new { name = "Album", mimeType = "application/vnd.google-apps.folder",
                capabilities = new { canListChildren = true } }),
            "/drive/v3/files" => Json(new { nextPageToken = "repeated", incompleteSearch, files = new[] { Flac("visible", "Mẫu.flac") } }),
            var unexpected => throw new InvalidOperationException(unexpected)
        }));
        var (client, store) = Client(http, "folder");
        var previous = new DriveConnection("test-client", "existing-account", "existing-refresh");
        store.Save(previous);

        await Assert.ThrowsAsync<DriveException>(() => client.ImportAsync(new Progress<string>(), CancellationToken.None));

        Assert.Equal(previous, store.Read());
    }

    [Fact]
    public async Task AnEmptyFolderDoesNotReplaceAnotherAccountsConnection()
    {
        using var http = new HttpClient(new DriveHttp(uri => uri.AbsolutePath switch
        {
            "/drive/v3/files/folder" => Json(new { name = "Trống", mimeType = "application/vnd.google-apps.folder",
                capabilities = new { canListChildren = true } }),
            "/drive/v3/files" => Json(new { files = Array.Empty<object>() }),
            var unexpected => throw new InvalidOperationException(unexpected)
        }));
        var (client, store) = Client(http, "folder");
        var previous = new DriveConnection("test-client", "existing-account", "existing-refresh");
        store.Save(previous);

        var imported = Assert.IsType<DriveClient.Import>(await client.ImportAsync(new Progress<string>(), CancellationToken.None));

        Assert.Empty(imported.Tracks);
        Assert.Equal(1, imported.EmptyFolders);
        Assert.Equal(previous, store.Read());
    }

    [Fact]
    public async Task AnEmptyFolderCanBeRefreshedAfterTheFirstConnection()
    {
        using var http = new HttpClient(new DriveHttp(uri => uri.AbsolutePath switch
        {
            "/drive/v3/files/folder" => Folder("Album mới"),
            "/drive/v3/files" => Json(new { files = Array.Empty<object>() }),
            var unexpected => throw new InvalidOperationException(unexpected)
        }));
        var (client, store) = Client(http, "folder");

        var imported = Assert.IsType<DriveClient.Import>(await client.ImportAsync(new Progress<string>(), CancellationToken.None));

        Assert.Empty(imported.Tracks);
        Assert.Equal("folder", Assert.Single(imported.Folders).Folder.FolderId);
        Assert.Equal("test-account", store.Read()?.AccountId);
    }

    [Fact]
    public async Task RefreshAfterRestartUpdatesOnlyAuthorizedMetadataForTheConnectedAccount()
    {
        bool refreshing = false;
        using var http = new HttpClient(new DriveHttp(uri => uri.AbsolutePath switch
        {
            "/drive/v3/files/folder" => Folder(refreshing ? "Tên mới" : "Tên cũ"),
            "/drive/v3/files/missing" when refreshing => new HttpResponseMessage(HttpStatusCode.NotFound),
            "/drive/v3/files" when QueryHelpers.ParseQuery(uri.Query)["q"] == "'folder' in parents and trashed = false" =>
                refreshing ? Json(new { files = new[] { Flac("same", "Giữ nguyên.flac"),
                    Flac("renamed", "Tên bài mới.flac", md5: "900150983CD24FB0D6963F7D28E17F72"),
                    Flac("new", "Bài mới.FLAC") } }) : Json(new { files = new[] { Flac("same", "Giữ nguyên.flac"),
                    Flac("renamed", "Tên bài cũ.flac"), Flac("missing-file", "Bài ngoài danh sách.flac") } }),
            var unexpected => throw new InvalidOperationException(unexpected)
        }));
        var (client, store) = Client(http, "folder");
        string database = Path.Combine(_directory.FullName, "library.db");
        var firstScan = new DateTimeOffset(2026, 11, 20, 8, 0, 0, TimeSpan.Zero);
        var clock = new FolderClock(firstScan);
        var library = new DriveLibrary(database, clock);
        var imported = Assert.IsType<DriveClient.Import>(await client.ImportAsync(new Progress<string>(), CancellationToken.None));
        var selected = Assert.Single(imported.Folders).Folder;
        var missing = new DriveFolder("test-account", "missing", "Không còn truy cập");
        library.SaveImport(imported.Tracks, [.. imported.Folders, new(missing, [])], CancellationToken.None);
        library.Save([], [selected with { AccountId = "other-account" }], CancellationToken.None);

        refreshing = true;
        clock.UtcNow = firstScan.AddHours(1);
        var reopened = new DriveLibrary(database, clock);
        var savedConnection = new DriveClient(Path.Combine(_directory.FullName, "test-oauth.json"), store, http,
            (_, _) => throw new InvalidOperationException("Refresh should not open the Picker."));
        string accountId = Assert.IsType<string>(savedConnection.GetConnectedAccountId());
        var folders = reopened.ListFolders(accountId);
        Assert.Equal(2, folders.Count);
        var result = await savedConnection.RefreshFoldersAsync(accountId, folders, new Progress<string>(), CancellationToken.None);
        var changes = reopened.SaveFolderRefresh(result.Folders, CancellationToken.None, result.UnavailableFolders);

        Assert.Equal(missing.FolderId, Assert.Single(result.UnavailableFolders).FolderId);
        Assert.Equal(1, changes.Unavailable);
        Assert.Equal(1, changes.Tracks.Added);
        Assert.Equal(1, changes.Tracks.Updated);
        Assert.Equal("Tên mới", Assert.Single(result.Folders).Folder.Name);
        var refreshedFolders = reopened.ListFolders(accountId);
        var failedFolder = Assert.Single(refreshedFolders, folder => folder.FolderId == missing.FolderId);
        Assert.Equal(firstScan, failedFolder.LastSuccessfulScanUtc);
        Assert.Equal(clock.UtcNow, failedFolder.LastUnavailableCheckUtc);
        Assert.Equal(clock.UtcNow, Assert.Single(refreshedFolders, folder => folder.FolderId == selected.FolderId).LastSuccessfulScanUtc);
        Assert.Equal("Tên cũ", Assert.Single(reopened.ListFolders("other-account")).Name);
        Assert.Contains(reopened.List(), row => row.Track.FileId == "missing-file");
        var changedTrack = Assert.Single(reopened.List(), row => row.Track.FileId == "renamed").Track;
        Assert.Equal("Tên bài mới.flac", changedTrack.Name);
        Assert.Equal("900150983CD24FB0D6963F7D28E17F72", changedTrack.Revision);
        Assert.Equal(new DriveLibrary.TrackChanges(0, 0), reopened.SaveFolderRefresh(result.Folders, CancellationToken.None).Tracks);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FolderAccessWarningPersistsThroughNetworkFailureAndClearsAfterACompleteSuccess(bool filePermissionDenied)
    {
        const string accountId = "test-account";
        bool canList = false;
        bool online = true;
        using var http = new HttpClient(new DriveHttp(uri =>
        {
            if (!online)
            {
                throw new HttpRequestException(HttpRequestError.NameResolutionError, "Mất mạng trong dữ liệu thử");
            }

            return uri.AbsolutePath switch
            {
                "/drive/v3/files/folder" when !canList && filePermissionDenied => new HttpResponseMessage(HttpStatusCode.Forbidden)
                {
                    Content = JsonContent.Create(new { error = new { errors = new[] { new { reason = "appNotAuthorizedToFile" } } } })
                },
                "/drive/v3/files/folder" => Json(new { name = "Nhạc", mimeType = "application/vnd.google-apps.folder",
                    capabilities = new { canListChildren = canList } }),
                "/drive/v3/files" => Json(new { files = new[] { Flac("song", "Bài.flac") } }),
                var unexpected => throw new InvalidOperationException(unexpected)
            };
        }));
        var (client, store) = Client(http, "folder");
        store.Save(new DriveConnection("test-client", accountId, "test-refresh"));
        string database = Path.Combine(_directory.FullName, "library.db");
        var originalScan = new DateTimeOffset(2026, 11, 21, 8, 0, 0, TimeSpan.Zero);
        var clock = new FolderClock(originalScan);
        var library = new DriveLibrary(database, clock);
        var folder = new DriveFolder(accountId, "folder", "Nhạc");
        var track = new DriveTrack(accountId, "song", "Bài.flac", 100, "2", null);
        library.SaveImport([track], [new(folder, [track]), new(folder with { AccountId = "other" }, [])], CancellationToken.None);

        clock.UtcNow = originalScan.AddHours(1);
        var blocked = await client.RefreshFoldersAsync(accountId, library.ListFolders(accountId), new Progress<string>(), CancellationToken.None);
        Assert.Empty(blocked.Folders);
        Assert.Single(blocked.UnavailableFolders);
        var changes = library.SaveFolderRefresh(blocked.Folders, CancellationToken.None, blocked.UnavailableFolders);
        Assert.Equal(1, changes.Unavailable);

        var reopened = new DriveLibrary(database, clock);
        var saved = Assert.Single(reopened.ListFolders(accountId));
        Assert.Equal(clock.UtcNow, saved.LastUnavailableCheckUtc);
        Assert.Equal(originalScan, saved.LastSuccessfulScanUtc);
        Assert.Null(Assert.Single(reopened.ListFolders("other")).LastUnavailableCheckUtc);
        var (tracks, folders) = reopened.ReadContents();
        var libraryFilter = new DriveLibraryFilter(tracks, folders);
        var unavailableOption = Assert.Single(libraryFilter.Folders, option => option.Id?.AccountId == accountId);
        Assert.Equal($"{unavailableOption.Label} · Không đọc được", unavailableOption.DisplayLabel);
        Assert.Equal(track.Id, Assert.Single(libraryFilter.Apply("", folder: unavailableOption.Id)).Track.Id);
        var otherOption = Assert.Single(libraryFilter.Folders, option => option.Id?.AccountId == "other");
        Assert.Equal(otherOption.Label, otherOption.DisplayLabel);

        clock.UtcNow = originalScan.AddHours(2);
        online = false;
        var networkError = await Assert.ThrowsAsync<DriveException>(() =>
            client.RefreshFoldersAsync(accountId, [saved], new Progress<string>(), CancellationToken.None));
        Assert.True(networkError.NetworkUnavailable);
        Assert.Equal(saved, Assert.Single(reopened.ListFolders(accountId)));

        online = true;
        canList = true;
        var restored = await client.RefreshFoldersAsync(accountId, [saved], new Progress<string>(), CancellationToken.None);
        Assert.Empty(restored.UnavailableFolders);
        reopened.SaveFolderRefresh(restored.Folders, CancellationToken.None, restored.UnavailableFolders);
        var recovered = Assert.Single(new DriveLibrary(database).ListFolders(accountId));
        Assert.Null(recovered.LastUnavailableCheckUtc);
        Assert.Equal(clock.UtcNow, recovered.LastSuccessfulScanUtc);
        (tracks, folders) = reopened.ReadContents();
        var recoveredOption = Assert.Single(new DriveLibraryFilter(tracks, folders).Folders, option => option.Id == unavailableOption.Id);
        Assert.Equal(recoveredOption.Label, recoveredOption.DisplayLabel);
    }

    [Theory]
    [InlineData("domainPolicy")]
    [InlineData("insufficientPermissions")]
    [InlineData(null)]
    public async Task AmbiguousOrAccountWideForbiddenAbortsTheScanAfterAnEarlierUnavailableFolder(string? reason)
    {
        const string accountId = "test-account";
        using var http = new HttpClient(new DriveHttp(uri => uri.AbsolutePath switch
        {
            "/drive/v3/files/missing" => new HttpResponseMessage(HttpStatusCode.NotFound),
            "/drive/v3/files/folder" => new HttpResponseMessage(HttpStatusCode.Forbidden)
            {
                Content = JsonContent.Create(new { error = new { errors = new[] { new { reason } } } })
            },
            var unexpected => throw new InvalidOperationException(unexpected)
        }));
        var (client, store) = Client(http, "folder");
        store.Save(new DriveConnection("test-client", accountId, "test-refresh"));
        var missing = new DriveFolder(accountId, "missing", "Thư mục thiếu");
        var folder = new DriveFolder(accountId, "folder", "Thư mục khác");

        var error = await Assert.ThrowsAsync<DriveException>(() =>
            client.RefreshFoldersAsync(accountId, [missing, folder], new Progress<string>(), CancellationToken.None));

        Assert.Equal(HttpStatusCode.Forbidden, error.Status);
        Assert.False(error.FileUnavailable);
    }

    [Fact]
    public async Task PickerFolderMembershipPersistsAndCanBeFilteredWithSearchAndPins()
    {
        using var http = new HttpClient(new DriveHttp(uri => uri.AbsolutePath switch
        {
            "/drive/v3/files/folder" => Folder("Nhạc mưa"),
            "/drive/v3/files" => Json(new { files = new[] { Flac("song", "Mưa Đầu.flac"), Flac("other", "Mưa Cuối.flac") } }),
            "/drive/v3/files/direct" => Json(Flac("direct", "Mưa Riêng.flac")),
            var unexpected => throw new InvalidOperationException(unexpected)
        }));
        var (client, _) = Client(http, "folder,direct");
        var imported = Assert.IsType<DriveClient.Import>(await client.ImportAsync(new Progress<string>(), CancellationToken.None));
        string database = Path.Combine(_directory.FullName, "library.db");
        var library = new DriveLibrary(database);
        library.SaveImport(imported.Tracks, imported.Folders, CancellationToken.None);
        var folder = Assert.Single(imported.Folders).Folder;
        var separateTrack = imported.Tracks.Single(track => track.FileId == "song") with { AccountId = "another" };
        library.SaveImport([separateTrack], [new(folder with { AccountId = separateTrack.AccountId }, [separateTrack])], CancellationToken.None);

        var (tracks, folders) = new DriveLibrary(database).ReadContents();
        var tags = new AudioFileTags(null, "Ca sĩ", "Album thử");
        var filter = new DriveLibraryFilter(tracks.Select(row => row with { Tags = tags }).ToArray(), folders);
        var folderId = new DriveFolderId(folder.AccountId, folder.FolderId);
        var album = Assert.Single(filter.Albums, option => option.Id?.AccountId == folder.AccountId);

        Assert.Equal(2, filter.Folders.Count);
        Assert.Equal(2, filter.Folders.Select(option => option.Label).Distinct().Count());
        Assert.Equal(2, filter.Apply("mua", folder: folderId).Count);
        Assert.Equal(2, filter.Apply("mua", album: album.Id, folder: folderId).Count);
        var pinned = new HashSet<DriveTrackId> { separateTrack.Id, new(folder.AccountId, "song"), new(folder.AccountId, "direct") };
        Assert.Equal(new DriveTrackId(folder.AccountId, "song"), Assert.Single(filter.Apply("mua dau", pinned, folder: folderId)).Track.Id);
        Assert.Equal(4, filter.Apply("").Count);
    }

    [Fact]
    public void SuccessfulFolderRefreshMovesMembershipAndKeepsTheLibraryReference()
    {
        var library = new DriveLibrary(Path.Combine(_directory.FullName, "library.db"));
        var before = new DriveFolder("account", "before", "A");
        var after = new DriveFolder("account", "after", "B");
        var track = new DriveTrack("account", "moving", "Bài hát.flac", 128, "v1", null);
        library.SaveImport([track], [new(before, [track]), new(after, [])], CancellationToken.None);
        var known = library.ListFolders("account").ToDictionary(folder => folder.FolderId);

        library.SaveFolderRefresh([new(known[before.FolderId], []), new(known[after.FolderId], [track])], CancellationToken.None);

        var (tracks, folders) = library.ReadContents();
        var filter = new DriveLibraryFilter(tracks, folders);
        Assert.Empty(filter.Apply("", folder: new DriveFolderId("account", "before")));
        Assert.Equal(track, Assert.Single(filter.Apply("", folder: new DriveFolderId("account", "after"))).Track);
        Assert.Equal(track, Assert.Single(filter.Apply("")).Track);

        Assert.True(library.ForgetFolder(known[after.FolderId]));
        library.Save([track], [after], CancellationToken.None);
        var (knownTracks, currentFolders) = library.ReadContents();
        Assert.Empty(new DriveLibraryFilter(knownTracks, currentFolders).Apply("", folder: new DriveFolderId("account", "after")));
    }

    [Fact]
    public void ForgettingASelectedFolderKeepsTheTracksAndRejectsAnInFlightRefreshOfThatFolder()
    {
        string database = Path.Combine(_directory.FullName, "library.db");
        var library = new DriveLibrary(database);
        var selected = new DriveFolder("account", "selected", "Nhạc cũ");
        var other = new DriveFolder("account", "other", selected.Name);
        var differentAccount = selected with { AccountId = "account-b" };
        var track = new DriveTrack("account", "song", "Bài cũ.flac", 128, "v1", null);
        library.Save([track], [selected, other, differentAccount], CancellationToken.None);
        var saved = library.ListFolders("account").ToDictionary(folder => folder.FolderId);
        selected = saved[selected.FolderId];
        other = saved[other.FolderId];
        differentAccount = Assert.Single(library.ListFolders("account-b"));

        Assert.True(library.ForgetFolder(selected));
        Assert.False(library.ForgetFolder(selected));
        var reopened = new DriveLibrary(database);
        var refresh = reopened.SaveFolderRefresh([
            new(selected with { Name = "Tên mới" }, [track with { Name = "Lần quét cũ.flac" }]),
            new(other, [track with { FileId = "other-song", Name = "Bài mới.flac" }])
        ], CancellationToken.None);

        Assert.Equal(1, refresh.Checked);
        Assert.Equal(new DriveLibrary.TrackChanges(1, 0), refresh.Tracks);
        var updatedOther = Assert.Single(reopened.ListFolders("account"));
        Assert.Equal(other, updatedOther with { LastSuccessfulScanUtc = null });
        Assert.NotNull(updatedOther.LastSuccessfulScanUtc);
        Assert.Equal(differentAccount, Assert.Single(reopened.ListFolders("account-b")));
        Assert.Contains(reopened.List(), row => row.Track == track);
    }

    [Fact]
    public void ARefreshFromBeforeForgettingCannotUpdateTheSameFolderAfterItIsTrackedAgain()
    {
        string database = Path.Combine(_directory.FullName, "library.db");
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString()))
        {
            connection.Open();
            using var legacy = connection.CreateCommand();
            legacy.CommandText = """
                CREATE TABLE drive_folders (account_id TEXT NOT NULL, folder_id TEXT NOT NULL, name TEXT NOT NULL,
                    PRIMARY KEY (account_id, folder_id));
                INSERT INTO drive_folders VALUES ('account', 'folder', 'Tên cũ');
                """;
            legacy.ExecuteNonQuery();
        }
        var clock = new FolderClock(new DateTimeOffset(2026, 11, 20, 8, 0, 0, TimeSpan.Zero));
        var library = new DriveLibrary(database, clock);
        var selected = new DriveFolder("account", "folder", "Tên cũ");
        var track = new DriveTrack("account", "song", "Bài cũ.flac", 128, "v1", null);
        library.Save([track], [selected], CancellationToken.None);
        var oldSelection = Assert.Single(library.ListFolders("account"));
        Assert.Null(oldSelection.LastSuccessfulScanUtc);
        Assert.True(library.ForgetFolder(oldSelection));
        var current = track with { Revision = "v2" };
        library.SaveImport([current], [new(selected with { Name = "Tên mới" }, [current])], CancellationToken.None);
        var timestamp = clock.UtcNow;
        clock.UtcNow = timestamp.AddDays(1);

        var stale = library.SaveFolderRefresh([new(oldSelection, [track, track with { FileId = "stale-track" }])], CancellationToken.None);
        var staleFailure = library.SaveFolderRefresh([], CancellationToken.None, [oldSelection]);

        Assert.Equal(0, stale.Checked);
        Assert.Equal(0, staleFailure.Unavailable);
        Assert.False(library.ForgetFolder(oldSelection));
        var refreshed = Assert.Single(library.ListFolders("account"));
        Assert.Equal("Tên mới", refreshed.Name);
        Assert.Equal(timestamp, refreshed.LastSuccessfulScanUtc);
        Assert.Null(refreshed.LastUnavailableCheckUtc);
        Assert.Equal("v2", Assert.Single(library.List()).Track.Revision);
        Assert.Equal(current.Id, Assert.Single(Assert.Single(library.ReadContents().Folders).Tracks));
    }

    [Fact]
    public void CancellingARefreshRollsBackTheTracksAndFolderNames()
    {
        var library = new DriveLibrary(Path.Combine(_directory.FullName, "library.db"));
        var folder = new DriveFolder("account", "folder", "Tên cũ");
        var track = new DriveTrack("account", "existing", "Bài cũ.flac", 128, "v1", null);
        library.Save([track], [folder], CancellationToken.None);
        folder = Assert.Single(library.ListFolders("account"));
        using var cancellation = new CancellationTokenSource();

        Assert.Throws<OperationCanceledException>(() => library.Save(ChangedTracks(), [folder with { Name = "Tên mới" }], cancellation.Token));

        Assert.Equal(track, Assert.Single(library.List()).Track);
        Assert.Equal(folder, Assert.Single(library.ListFolders("account")));

        IEnumerable<DriveTrack> ChangedTracks()
        {
            yield return track with { Name = "Bài mới.flac", Revision = "v2" };
            cancellation.Cancel();
        }
    }

    private (DriveClient Client, DriveConnectionStore Store) Client(HttpClient http, string pickedIds)
    {
        string credentials = Path.Combine(_directory.FullName, "test-oauth.json");
        File.WriteAllText(credentials, """{"installed":{"client_id":"test-client"}}""");
        var store = new DriveConnectionStore(Path.Combine(_directory.FullName, "connection.bin"));
        return (new DriveClient(credentials, store, http, async (authorization, cancellationToken) =>
        {
            var query = QueryHelpers.ParseQuery(authorization.Query);
            Assert.Equal("https://www.googleapis.com/auth/drive.file", (string?)query["scope"]);
            Assert.Equal("true", (string?)query["allow_folder_selection"]);
            Assert.Equal("S256", (string?)query["code_challenge_method"]);
            using var loopback = new HttpClient();
            string callback = QueryHelpers.AddQueryString(query["redirect_uri"].ToString(), new Dictionary<string, string?>
            {
                ["code"] = "test-code", ["state"] = query["state"].ToString(), ["picked_file_ids"] = pickedIds
            });
            using var response = await loopback.GetAsync(callback, cancellationToken);
            response.EnsureSuccessStatusCode();
        }), store);
    }

    private static object Flac(string id, string name, bool canDownload = true, string mime = "audio/flac",
        string md5 = "D41D8CD98F00B204E9800998ECF8427E") =>
        new { id, name, mimeType = mime, size = "100", md5Checksum = md5,
            capabilities = new { canDownload } };

    private static HttpResponseMessage Folder(string name) => Json(new
    {
        name, mimeType = "application/vnd.google-apps.folder", capabilities = new { canListChildren = true }
    });

    private static HttpResponseMessage Json(object data) => new(HttpStatusCode.OK) { Content = JsonContent.Create(data) };

    private sealed class DriveHttp(Func<Uri, HttpResponseMessage> files) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var uri = request.RequestUri!;
            if (uri.Host == "oauth2.googleapis.com")
            {
                return Task.FromResult(Json(new { access_token = "test-token", refresh_token = "test-refresh", expires_in = 3600 }));
            }

            Assert.Equal("www.googleapis.com", uri.Host);
            Assert.Equal("test-token", request.Headers.Authorization?.Parameter);
            Assert.False(QueryHelpers.ParseQuery(uri.Query).ContainsKey("alt"));
            return Task.FromResult(uri.AbsolutePath == "/drive/v3/about"
                ? Json(new { user = new { permissionId = "test-account" } }) : files(uri));
        }
    }

    public void Dispose() => _directory.Delete(recursive: true);
}
