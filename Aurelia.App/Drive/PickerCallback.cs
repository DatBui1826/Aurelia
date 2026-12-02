using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Aurelia.App.Drive;

internal static class PickerCallback
{
    internal sealed record Selection(string Code, string FileId);

    public static async Task<(WebApplication Server, Uri Redirect, Task<Selection?> Result)> StartAsync(
        string state, CancellationToken cancellationToken)
    {
        const string callbackPath = "/aurelia-picker";
        var completion = new TaskCompletionSource<Selection?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var builder = WebApplication.CreateSlimBuilder();
        // The OAuth response URL carries a one-time code and must not be logged.
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.AddServerHeader = false;
            options.Listen(IPAddress.Loopback, 0);
            options.Limits.MaxRequestLineSize = 4096;
        });
        var server = builder.Build();
        server.MapGet(callbackPath, (HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            var query = context.Request.Query;
            if (query["state"].Count != 1 || !CryptographicOperations.FixedTimeEquals(
                    Encoding.UTF8.GetBytes(query["state"].ToString()), Encoding.UTF8.GetBytes(state)))
            {
                return Results.Text("Yêu cầu không hợp lệ.", statusCode: StatusCodes.Status400BadRequest);
            }

            string? error = query["error"];
            string? code = query["code"];
            string[] files = query["picked_file_ids"].ToString().Split(',', StringSplitOptions.TrimEntries |
                StringSplitOptions.RemoveEmptyEntries);
            if (error == "access_denied" || (string.IsNullOrEmpty(error) && files.Length == 0))
            {
                completion.TrySetResult(null);
            }
            else if (!string.IsNullOrEmpty(error) || query["code"].Count != 1 || string.IsNullOrWhiteSpace(code) ||
                     query["picked_file_ids"].Count != 1 || files.Length != 1 ||
                     files[0].Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('-' or '_')))
            {
                completion.TrySetException(new DriveProbeException("Google Picker không trả về một lựa chọn hợp lệ."));
            }
            else
            {
                completion.TrySetResult(new Selection(code, files[0]));
            }

            return Results.Text("Bạn có thể đóng thẻ này và quay lại Aurelia.");
        });

        try
        {
            await server.StartAsync(cancellationToken).ConfigureAwait(false);
            return (server, new Uri(new Uri(server.Urls.Single()), callbackPath), completion.Task);
        }
        catch
        {
            await server.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
}
