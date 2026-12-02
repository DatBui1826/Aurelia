using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Aurelia.Audio;

namespace Aurelia.App.Drive;

internal sealed class DriveProbeException(string message) : Exception(message);

internal static class DriveProbe
{
    private const string DriveFileScope = "https://www.googleapis.com/auth/drive.file";
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false });

    internal sealed record Download(string Name, long Size, TrackFormat Format);

    public static async Task<Download?> RunAsync(IProgress<string> status, CancellationToken cancellationToken)
    {
        var (clientId, secret) = await ReadClientAsync(cancellationToken).ConfigureAwait(false);
        string state = RandomUrlToken();
        string verifier = RandomUrlToken();
        string challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        string code;
        string fileId;
        string redirectUri;

        var (server, redirect, result) = await PickerCallback.StartAsync(state, cancellationToken).ConfigureAwait(false);
        await using (server.ConfigureAwait(false))
        {
            redirectUri = redirect.AbsoluteUri;
            using var query = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = clientId,
                ["redirect_uri"] = redirectUri,
                ["scope"] = DriveFileScope,
                ["response_type"] = "code",
                ["prompt"] = "consent",
                ["trigger_onepick"] = "true",
                ["code_challenge"] = challenge,
                ["code_challenge_method"] = "S256",
                ["state"] = state
            });
            string url = "https://accounts.google.com/o/oauth2/v2/auth?" +
                await query.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            using var browser = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            var selection = await result.WaitAsync(cancellationToken).ConfigureAwait(false);
            await server.StopAsync(cancellationToken).ConfigureAwait(false);
            if (selection is null)
            {
                return null;
            }

            (code, fileId) = selection;
        }

        status.Report("Đang đọc thông tin file từ Google Drive…");
        string token = await ExchangeCodeAsync(code, clientId, secret, redirectUri, verifier, cancellationToken)
            .ConfigureAwait(false);
        string fileUrl = "https://www.googleapis.com/drive/v3/files/" + Uri.EscapeDataString(fileId);
        using var metadata = await GetMetadataAsync(fileUrl, token, cancellationToken).ConfigureAwait(false);
        JsonElement file = metadata.RootElement;
        string? name = ReadString(file, "name");
        if (name is null || !name.EndsWith(".flac", StringComparison.OrdinalIgnoreCase))
        {
            throw new DriveProbeException("Hãy chọn một file có đuôi .flac trong Google Drive.");
        }

        if (!file.TryGetProperty("capabilities", out var capabilities) ||
            !capabilities.TryGetProperty("canDownload", out var canDownload) || canDownload.ValueKind != JsonValueKind.True)
        {
            throw new DriveProbeException("Tài khoản này không có quyền tải file đã chọn.");
        }

        status.Report("Đang tải file FLAC để kiểm tra…");
        using var request = DriveRequest(fileUrl + "?alt=media&supportsAllDrives=true", token);
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        RequireSuccess(response, "tải file");
        await using var data = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        byte[] header = new byte[42];
        await data.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
        using var flacHeader = new MemoryStream(header, writable: false);
        TrackFormat format = TrackFormat.ReadFlac(flacHeader);

        byte[] buffer = new byte[64 * 1024];
        long bytesRead = header.Length;
        int read;
        while ((read = await data.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) != 0)
        {
            bytesRead += read;
        }

        if (long.TryParse(ReadString(file, "size"), out long expected) && expected != bytesRead)
        {
            throw new DriveProbeException("Kích thước file tải về không khớp với thông tin trên Drive. Hãy thử lại.");
        }

        return new Download(name, bytesRead, format);
    }

    private static async Task<(string ClientId, string? Secret)> ReadClientAsync(CancellationToken cancellationToken)
    {
        string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Aurelia", "google-oauth-desktop.json");
        if (!File.Exists(path))
        {
            throw new DriveProbeException("Đặt file OAuth Desktop app vào %LOCALAPPDATA%\\Aurelia\\google-oauth-desktop.json rồi thử lại.");
        }

        await using var file = File.OpenRead(path);
        using var json = await JsonDocument.ParseAsync(file, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (json.RootElement.ValueKind != JsonValueKind.Object ||
            !json.RootElement.TryGetProperty("installed", out var installed) || installed.ValueKind != JsonValueKind.Object ||
            ReadString(installed, "client_id") is not { Length: > 0 } id)
        {
            throw new DriveProbeException("File OAuth không hợp lệ. Hãy dùng JSON của OAuth client loại Desktop app.");
        }

        return (id, ReadString(installed, "client_secret"));
    }

    private static async Task<string> ExchangeCodeAsync(string code, string clientId, string? secret, string redirectUri,
        string verifier, CancellationToken cancellationToken)
    {
        var parameters = new Dictionary<string, string>
        {
            ["client_id"] = clientId,
            ["code"] = code,
            ["code_verifier"] = verifier,
            ["grant_type"] = "authorization_code",
            ["redirect_uri"] = redirectUri
        };
        if (!string.IsNullOrEmpty(secret))
        {
            parameters["client_secret"] = secret;
        }

        using var content = new FormUrlEncodedContent(parameters);
        using var response = await Http.PostAsync("https://oauth2.googleapis.com/token", content, cancellationToken)
            .ConfigureAwait(false);
        RequireSuccess(response, "xác thực quyền truy cập");
        await using var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var json = await JsonDocument.ParseAsync(body, cancellationToken: cancellationToken).ConfigureAwait(false);
        return ReadString(json.RootElement, "access_token") is { Length: > 0 } token ? token :
            throw new DriveProbeException("Google không trả về quyền truy cập Drive. Hãy thử lại.");
    }

    private static async Task<JsonDocument> GetMetadataAsync(string url, string token, CancellationToken cancellationToken)
    {
        using var request = DriveRequest(url + "?fields=name,size,capabilities(canDownload)&supportsAllDrives=true", token);
        using var response = await Http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        RequireSuccess(response, "đọc thông tin file");
        await using var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        return await JsonDocument.ParseAsync(body, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    private static HttpRequestMessage DriveRequest(string url, string token)
        => new(HttpMethod.Get, url) { Headers = { Authorization = new AuthenticationHeaderValue("Bearer", token) } };

    private static void RequireSuccess(HttpResponseMessage response, string action)
    {
        if (!response.IsSuccessStatusCode)
        {
            throw new DriveProbeException($"Google không thể {action} (HTTP {(int)response.StatusCode}).");
        }
    }

    private static string? ReadString(JsonElement json, string property)
        => json.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string RandomUrlToken() => Base64Url(RandomNumberGenerator.GetBytes(32));

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
