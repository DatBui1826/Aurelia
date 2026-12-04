using System.Net;
using System.Net.Http.Json;
using Aurelia.App.Drive;
using Microsoft.AspNetCore.WebUtilities;
using Xunit;

namespace Aurelia.Tests;

public sealed class DriveFolderImportTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("Aurelia.FolderImport.");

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
        Assert.Equal(1, imported.Folders);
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
        Assert.Equal(1, imported.Folders);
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

    private static object Flac(string id, string name, bool canDownload = true, string mime = "audio/flac") =>
        new { id, name, mimeType = mime, size = "100", md5Checksum = "D41D8CD98F00B204E9800998ECF8427E",
            capabilities = new { canDownload } };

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
