using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Aurelia.App.Drive;

internal sealed class DriveClient(string credentialsPath, DriveConnectionStore store, HttpClient? http = null,
    Func<Uri, CancellationToken, Task>? openAuthorizationPage = null)
{
    private const string DriveFileScope = "https://www.googleapis.com/auth/drive.file";
    private const string EmbeddedCredentialsResource = "Aurelia.OAuthClient.json";
    private const string DriveUrl = "https://www.googleapis.com/drive/v3/";
    private const string FolderMimeType = "application/vnd.google-apps.folder";
    private const string TrackMetadataFields = "name,size,version,md5Checksum,trashed,mimeType";
    private static readonly HttpClient DefaultHttp = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(30)
    };
    private readonly HttpClient _http = http ?? DefaultHttp;
    private AccessToken? _token;
    private DriveConnection? _connection;

    internal sealed record Import(string AccountId, IReadOnlyList<DriveTrack> Tracks, int Skipped,
        IReadOnlyList<DriveFolderListing> Folders, int EmptyFolders);
    internal sealed record FolderRefresh(IReadOnlyList<DriveFolderListing> Folders, IReadOnlyList<DriveFolder> UnavailableFolders);
    private sealed record AccessToken(string Value, string? RefreshToken, DateTimeOffset ExpiresAt);

    public async Task<Import?> ImportAsync(IProgress<string> progress, CancellationToken cancellationToken)
    {
        var selection = await AuthorizeAsync(chooseFiles: true, cancellationToken).ConfigureAwait(false);
        if (selection is null)
        {
            return null;
        }

        var (connection, token, fileIds) = selection.Value;
        progress.Report("Đang đọc các mục đã chọn…");
        var tracks = new List<DriveTrack>();
        int skipped = 0;
        var folders = new List<DriveFolderListing>();
        int emptyFolders = 0;
        foreach (string fileId in fileIds)
        {
            try
            {
                using var metadata = await ReadItemMetadataAsync(fileId, token.Value, cancellationToken).ConfigureAwait(false);
                var item = metadata.RootElement;
                if (ReadString(item, "mimeType") == FolderMimeType)
                {
                    var folder = new DriveFolder(connection.AccountId, fileId, "Thư mục Drive");
                    if (await ReadFolderContentsAsync(folder, item, token.Value, progress, cancellationToken).ConfigureAwait(false)
                        is not { } found)
                    {
                        skipped++;
                        continue;
                    }

                    folders.Add(found);
                    if (found.Tracks.Count == 0)
                    {
                        emptyFolders++;
                    }
                    tracks.AddRange(found.Tracks);
                }
                else if (ReadTrack(connection.AccountId, fileId, item) is { } track)
                {
                    tracks.Add(track);
                }
                else
                {
                    skipped++;
                }
            }
            catch (DriveException exception) when (exception.FileUnavailable)
            {
                skipped++;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (tracks.Count > 0 || (folders.Count > 0 && store.Read() is null))
        {
            SaveConnection(connection, token);
        }
        return new Import(connection.AccountId, tracks.DistinctBy(track => track.Id).ToArray(), skipped, folders, emptyFolders);
    }

    public string? GetConnectedAccountId() => store.Read()?.AccountId;

    public async Task<FolderRefresh> RefreshFoldersAsync(string accountId, IReadOnlyList<DriveFolder> folders,
        IProgress<string> progress, CancellationToken cancellationToken)
    {
        if (folders.Any(folder => folder.AccountId != accountId))
        {
            throw new ArgumentException("All refreshed folders must belong to the connected account.", nameof(folders));
        }

        var checkedFolders = new List<DriveFolderListing>();
        var unavailableFolders = new List<DriveFolder>();
        try
        {
            string token = await GetAccessTokenAsync(accountId, cancellationToken).ConfigureAwait(false);
            foreach (var folder in folders)
            {
                try
                {
                    using var metadata = await ReadItemMetadataAsync(folder.FolderId, token, cancellationToken).ConfigureAwait(false);
                    if (await ReadFolderContentsAsync(folder, metadata.RootElement, token, progress, cancellationToken)
                        .ConfigureAwait(false) is { } found)
                    {
                        checkedFolders.Add(found);
                        continue;
                    }
                }
                catch (DriveException exception) when (exception.ConfirmedItemUnavailable)
                {
                    // Keep the local reference. The folder may become accessible again later.
                }
                catch (DriveException exception) when (exception.Status == HttpStatusCode.Forbidden && exception.FileUnavailable)
                {
                    throw new DriveException("Google Drive từ chối lượt cập nhật. Hãy kiểm tra tài khoản đã kết nối và thử lại.",
                        exception.Status, innerException: exception);
                }
                unavailableFolders.Add(folder);
            }
        }
        catch (DriveException exception) when (exception.Status == HttpStatusCode.Unauthorized)
        {
            ForgetRejectedConnection(_connection);
            throw;
        }

        cancellationToken.ThrowIfCancellationRequested();
        return new FolderRefresh(checkedFolders, unavailableFolders);
    }

    public async Task<bool> ReconnectAsync(CancellationToken cancellationToken)
    {
        var selection = await AuthorizeAsync(chooseFiles: false, cancellationToken).ConfigureAwait(false);
        if (selection is null)
        {
            return false;
        }

        cancellationToken.ThrowIfCancellationRequested();
        SaveConnection(selection.Value.Connection, selection.Value.Token);
        return true;
    }

    public void Disconnect()
    {
        store.Clear();
        _connection = null;
        _token = null;
    }

    public async Task<(DriveTrack Track, string Token)> CheckTrackAsync(DriveTrack track, CancellationToken cancellationToken)
    {
        try
        {
            string token = await GetAccessTokenAsync(track.AccountId, cancellationToken).ConfigureAwait(false);
            DriveTrack current = await GetTrackAsync(track.AccountId, track.FileId, token, cancellationToken).ConfigureAwait(false)
                ?? throw new DriveException("File này không còn là FLAC có thể tải từ Google Drive.", fileUnavailable: true);
            return (current, token);
        }
        catch (DriveException exception) when (exception.Status == HttpStatusCode.Unauthorized)
        {
            ForgetRejectedConnection(_connection);
            throw;
        }
    }

    public async Task<bool> HasSavedConnectionAsync(string accountId, CancellationToken cancellationToken)
    {
        var (clientId, _) = await ReadClientAsync(cancellationToken).ConfigureAwait(false);
        return store.Read() is { } connection && connection.AccountId == accountId && connection.ClientId == clientId;
    }

    public async Task<HttpResponseMessage> OpenDownloadAsync(DriveTrack track, string token,
        CancellationToken cancellationToken)
    {
        using var request = DriveRequest(FileUrl(track.FileId) + "?alt=media&supportsAllDrives=true", token);
        var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            await RequireDriveSuccessAsync(response, "tải file", timeout.Token).ConfigureAwait(false);
            return response;
        }
        catch (DriveException exception) when (exception.Status == HttpStatusCode.Unauthorized)
        {
            response.Dispose();
            ForgetRejectedConnection(_connection);
            throw;
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    private async Task<(DriveConnection Connection, AccessToken Token, IReadOnlyList<string> FileIds)?> AuthorizeAsync(
        bool chooseFiles, CancellationToken cancellationToken)
    {
        var (clientId, secret) = await ReadClientAsync(cancellationToken).ConfigureAwait(false);
        string state = RandomUrlToken();
        string verifier = RandomUrlToken();
        string challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var (server, redirect, result) = await PickerCallback.StartAsync(state, chooseFiles, cancellationToken)
            .ConfigureAwait(false);
        PickerCallback.Selection? selection;
        await using (server.ConfigureAwait(false))
        {
            var parameters = new Dictionary<string, string>
            {
                ["client_id"] = clientId,
                ["redirect_uri"] = redirect.AbsoluteUri,
                ["scope"] = DriveFileScope,
                ["response_type"] = "code",
                ["prompt"] = "consent",
                ["access_type"] = "offline",
                ["code_challenge"] = challenge,
                ["code_challenge_method"] = "S256",
                ["state"] = state
            };
            if (chooseFiles)
            {
                parameters["trigger_onepick"] = "true";
                parameters["allow_multiple"] = "true";
                parameters["allow_folder_selection"] = "true";
            }

            using var query = new FormUrlEncodedContent(parameters);
            string url = "https://accounts.google.com/o/oauth2/v2/auth?" +
                await query.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (openAuthorizationPage is null)
            {
                using var browser = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            else
            {
                await openAuthorizationPage(new Uri(url), cancellationToken).ConfigureAwait(false);
            }
            selection = await result.WaitAsync(cancellationToken).ConfigureAwait(false);
            await server.StopAsync(cancellationToken).ConfigureAwait(false);
        }

        if (selection is null)
        {
            return null;
        }

        AccessToken token = await DriveRetry.RunAsync(cancel => RequestTokenAsync(clientId, secret, new Dictionary<string, string>
        {
            ["code"] = selection.Code,
            ["code_verifier"] = verifier,
            ["grant_type"] = "authorization_code",
            ["redirect_uri"] = redirect.AbsoluteUri
        }, cancel), cancellationToken).ConfigureAwait(false);
        using var user = await ReadDriveJsonAsync(DriveUrl + "about?fields=user(permissionId)", token.Value,
            "đọc tài khoản", cancellationToken).ConfigureAwait(false);
        string? accountId = user.RootElement.TryGetProperty("user", out var account) ? ReadString(account, "permissionId") : null;
        if (string.IsNullOrWhiteSpace(accountId))
        {
            throw new DriveException("Google Drive không trả về mã tài khoản. Hãy kết nối lại.");
        }

        string? refreshToken = token.RefreshToken;
        if (string.IsNullOrEmpty(refreshToken))
        {
            var saved = store.Read();
            if (saved?.AccountId == accountId && saved.ClientId == clientId)
            {
                refreshToken = saved.RefreshToken;
            }
        }

        if (string.IsNullOrEmpty(refreshToken))
        {
            throw new DriveException("Google chưa cấp quyền để dùng Drive sau khi mở lại Aurelia. Hãy kết nối lại.");
        }

        return (new DriveConnection(clientId, accountId, refreshToken), token, selection.FileIds);
    }

    private async Task<string> GetAccessTokenAsync(string accountId, CancellationToken cancellationToken)
    {
        var (clientId, secret) = await ReadClientAsync(cancellationToken).ConfigureAwait(false);
        DriveConnection? connection = store.Read();
        if (connection?.AccountId != accountId || connection.ClientId != clientId)
        {
            throw new DriveException("Hãy bấm Kết nối lại và chọn tài khoản Google Drive của bài này.");
        }

        if (connection == _connection && _token is { } token && token.ExpiresAt > DateTimeOffset.UtcNow.AddMinutes(1))
        {
            return token.Value;
        }

        AccessToken refreshed;
        try
        {
            refreshed = await DriveRetry.RunAsync(cancel => RequestTokenAsync(clientId, secret, new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token",
                ["refresh_token"] = connection.RefreshToken
            }, cancel), cancellationToken).ConfigureAwait(false);
        }
        catch (DriveException exception) when (exception.NeedsReconnect)
        {
            ForgetRejectedConnection(connection);
            throw;
        }
        if (!string.IsNullOrEmpty(refreshed.RefreshToken) && refreshed.RefreshToken != connection.RefreshToken)
        {
            connection = connection with { RefreshToken = refreshed.RefreshToken };
            store.Save(connection);
        }

        _connection = connection;
        _token = refreshed;
        return refreshed.Value;
    }

    private void SaveConnection(DriveConnection connection, AccessToken token)
    {
        store.Save(connection);
        _connection = connection;
        _token = token;
    }

    private void ForgetRejectedConnection(DriveConnection? connection)
    {
        if (connection is not null && store.Read() == connection)
        {
            Disconnect();
        }
    }

    private async Task<(string ClientId, string? Secret)> ReadClientAsync(CancellationToken cancellationToken)
    {
        Stream? stream = File.Exists(credentialsPath)
            ? File.OpenRead(credentialsPath)
            : typeof(DriveClient).Assembly.GetManifestResourceStream(EmbeddedCredentialsResource);
        if (stream is null)
        {
            throw new DriveException("Bản Aurelia này chưa được cấu hình kết nối Google Drive. Hãy tải bản phát hành chính thức hoặc đặt file OAuth vào %LOCALAPPDATA%\\Aurelia\\google-oauth-desktop.json.");
        }

        await using (stream)
        {
            using var json = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (json.RootElement.ValueKind != JsonValueKind.Object ||
                !json.RootElement.TryGetProperty("installed", out var installed) ||
                ReadString(installed, "client_id") is not { Length: > 0 } id)
            {
                throw new DriveException("Thông tin cấu hình Google Drive (OAuth) không hợp lệ. Hãy kiểm tra lại.");
            }

            return (id, ReadString(installed, "client_secret"));
        }
    }

    private async Task<AccessToken> RequestTokenAsync(string clientId, string? secret, Dictionary<string, string> parameters,
        CancellationToken cancellationToken)
    {
        parameters["client_id"] = clientId;
        if (!string.IsNullOrEmpty(secret))
        {
            parameters["client_secret"] = secret;
        }

        using var content = new FormUrlEncodedContent(parameters);
        using var response = await _http.PostAsync("https://oauth2.googleapis.com/token", content, cancellationToken)
            .ConfigureAwait(false);
        if (DriveRetry.IsTemporaryStatus(response.StatusCode) || response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            await RequireDriveSuccessAsync(response, "xác thực kết nối", cancellationToken).ConfigureAwait(false);
        }

        await using var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var json = await JsonDocument.ParseAsync(body, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            bool invalidGrant = ReadString(json.RootElement, "error") == "invalid_grant";
            throw new DriveException(invalidGrant
                ? "Quyền Google Drive đã hết hạn hoặc đã bị thu hồi. Hãy bấm Kết nối lại."
                : $"Google không xác thực được kết nối Drive (HTTP {(int)response.StatusCode}).",
                needsReconnect: invalidGrant);
        }

        string? token = ReadString(json.RootElement, "access_token");
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new DriveException("Google không trả về quyền truy cập Drive. Hãy thử lại.");
        }

        var expires = json.RootElement.TryGetProperty("expires_in", out var value) && value.TryGetInt32(out int seconds)
            ? DateTimeOffset.UtcNow.AddSeconds(seconds) : DateTimeOffset.UtcNow;
        return new AccessToken(token, ReadString(json.RootElement, "refresh_token"), expires);
    }

    private async Task<DriveTrack?> GetTrackAsync(string accountId, string fileId, string token,
        CancellationToken cancellationToken)
    {
        using var metadata = await ReadItemMetadataAsync(fileId, token, cancellationToken).ConfigureAwait(false);
        return ReadTrack(accountId, fileId, metadata.RootElement);
    }

    private Task<JsonDocument> ReadItemMetadataAsync(string fileId, string token, CancellationToken cancellationToken) =>
        ReadDriveJsonAsync(FileUrl(fileId) +
            $"?fields={TrackMetadataFields},driveId,capabilities(canDownload,canListChildren,canReadDrive)&supportsAllDrives=true",
            token, "đọc thông tin file", cancellationToken);

    private async Task<DriveFolderListing?> ReadFolderContentsAsync(DriveFolder folder,
        JsonElement item, string token, IProgress<string> progress, CancellationToken cancellationToken)
    {
        if (ReadString(item, "mimeType") != FolderMimeType || IsTrue(item, "trashed") || !HasCapability(item, "canListChildren"))
        {
            return null;
        }

        folder = folder with { Name = ReadString(item, "name") ?? folder.Name };
        progress.Report($"Đang đọc thư mục {folder.Name}…");
        string? driveId = HasCapability(item, "canReadDrive") ? ReadString(item, "driveId") : null;
        var tracks = await ListFolderTracksAsync(folder.AccountId, folder.FolderId, driveId, token, cancellationToken)
            .ConfigureAwait(false);
        return new DriveFolderListing(folder, tracks);
    }

    private async Task<IReadOnlyList<DriveTrack>> ListFolderTracksAsync(string accountId, string folderId, string? driveId,
        string token, CancellationToken cancellationToken)
    {
        string escapedId = folderId.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("'", "\\'", StringComparison.Ordinal);
        string query = Uri.EscapeDataString($"'{escapedId}' in parents and trashed = false");
        string fields = $"nextPageToken,incompleteSearch,files(id,{TrackMetadataFields},capabilities(canDownload))";
        string url = $"{DriveUrl}files?q={query}&fields={fields}&spaces=drive&pageSize=100" +
            "&supportsAllDrives=true&includeItemsFromAllDrives=true";
        url += string.IsNullOrWhiteSpace(driveId) ? "&corpora=user" : $"&corpora=drive&driveId={Uri.EscapeDataString(driveId)}";

        var tracks = new List<DriveTrack>();
        var pageTokens = new HashSet<string>(StringComparer.Ordinal);
        string? pageToken = null;
        do
        {
            string pageUrl = pageToken is null ? url : $"{url}&pageToken={Uri.EscapeDataString(pageToken)}";
            using var page = await ReadDriveJsonAsync(pageUrl, token, "đọc thư mục", cancellationToken).ConfigureAwait(false);
            var result = page.RootElement;
            if (IsTrue(result, "incompleteSearch"))
            {
                throw new DriveException("Google Drive trả danh sách thư mục chưa đầy đủ. Hãy thử lại hoặc chọn file trực tiếp.");
            }

            if (result.TryGetProperty("files", out var files))
            {
                foreach (var file in files.EnumerateArray())
                {
                    if (ReadString(file, "id") is { Length: > 0 } id && ReadTrack(accountId, id, file) is { } track)
                    {
                        tracks.Add(track);
                    }
                }
            }

            pageToken = ReadString(result, "nextPageToken");
            if (!string.IsNullOrEmpty(pageToken) && !pageTokens.Add(pageToken))
            {
                throw new DriveException("Google Drive lặp lại trang trong thư mục. Hãy thử lại hoặc chọn file trực tiếp.");
            }
        }
        while (!string.IsNullOrEmpty(pageToken));
        return tracks;
    }

    private static DriveTrack? ReadTrack(string accountId, string fileId, JsonElement file)
    {
        string? name = ReadString(file, "name");
        if (name is null || !name.EndsWith(".flac", StringComparison.OrdinalIgnoreCase) ||
            !long.TryParse(ReadString(file, "size"), out long size) || size < 42 ||
            IsTrue(file, "trashed") || ReadString(file, "mimeType") is FolderMimeType or "application/vnd.google-apps.shortcut" ||
            !HasCapability(file, "canDownload"))
        {
            return null;
        }

        string? md5 = ReadString(file, "md5Checksum");
        string revision = md5 ?? ReadString(file, "version") ?? throw new DriveException("Không xác định được phiên bản file trên Drive.");
        return new DriveTrack(accountId, fileId, name, size, revision, md5);
    }

    private static bool HasCapability(JsonElement file, string name) =>
        file.TryGetProperty("capabilities", out var capabilities) && IsTrue(capabilities, name);

    private static bool IsTrue(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private Task<JsonDocument> ReadDriveJsonAsync(string url, string token, string action,
        CancellationToken cancellationToken) => DriveRetry.RunAsync(async cancel =>
        {
            using var request = DriveRequest(url, token);
            using var response = await _http.SendAsync(request, cancel).ConfigureAwait(false);
            await RequireDriveSuccessAsync(response, action, cancel).ConfigureAwait(false);
            await using var body = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
            return await JsonDocument.ParseAsync(body, cancellationToken: cancel).ConfigureAwait(false);
        }, cancellationToken);

    private static string FileUrl(string id) => DriveUrl + "files/" + Uri.EscapeDataString(id);

    private static HttpRequestMessage DriveRequest(string url, string token)
        => new(HttpMethod.Get, url) { Headers = { Authorization = new AuthenticationHeaderValue("Bearer", token) } };

    internal static async Task RequireDriveSuccessAsync(HttpResponseMessage response, string action,
        CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        HttpStatusCode status = response.StatusCode;
        bool rateLimited = status == HttpStatusCode.TooManyRequests;
        bool quotaExceeded = false;
        bool itemPermissionDenied = false;
        if (status == HttpStatusCode.Forbidden)
        {
            try
            {
                string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                using var json = JsonDocument.Parse(body);
                if (json.RootElement.ValueKind == JsonValueKind.Object &&
                    json.RootElement.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object &&
                    error.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array)
                {
                    foreach (var entry in errors.EnumerateArray())
                    {
                        string? reason = ReadString(entry, "reason");
                        rateLimited |= reason is "rateLimitExceeded" or "userRateLimitExceeded";
                        quotaExceeded |= reason is "dailyLimitExceeded" or "downloadQuotaExceeded" or "quotaExceeded" or
                            "storageQuotaExceeded";
                        itemPermissionDenied |= reason is "appNotAuthorizedToFile" or "insufficientFilePermissions";
                    }
                }
            }
            catch (JsonException)
            {
                // Drive can return a non-JSON permission response.
            }
        }

        var header = response.Headers.RetryAfter;
        TimeSpan? retryAfter = header?.Delta ?? (header?.Date - DateTimeOffset.UtcNow);
        if (rateLimited || quotaExceeded)
        {
            throw new DriveException("Google Drive đang giới hạn yêu cầu hoặc lượt tải. Hãy thử lại sau.",
                status, retryable: rateLimited && !quotaExceeded, retryAfter: retryAfter);
        }

        throw new DriveException(status switch
        {
            HttpStatusCode.Unauthorized => "Kết nối Google Drive không còn hiệu lực. Hãy bấm Kết nối lại.",
            HttpStatusCode.Forbidden or HttpStatusCode.NotFound => "File không còn truy cập được. Hãy kiểm tra quyền tải hoặc chọn lại file.",
            _ => $"Google Drive không thể {action} (HTTP {(int)status})."
        }, status, retryable: DriveRetry.IsTemporaryStatus(status), retryAfter: retryAfter,
            fileUnavailable: status is HttpStatusCode.Forbidden or HttpStatusCode.NotFound,
            needsReconnect: status == HttpStatusCode.Unauthorized,
            confirmedItemUnavailable: status == HttpStatusCode.NotFound || itemPermissionDenied);
    }

    private static string? ReadString(JsonElement json, string property)
        => json.ValueKind == JsonValueKind.Object && json.TryGetProperty(property, out var value) &&
           value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string RandomUrlToken() => Base64Url(RandomNumberGenerator.GetBytes(32));
    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
