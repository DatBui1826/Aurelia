using System.Net;

namespace Aurelia.App.Drive;

internal sealed class DriveException(string message, HttpStatusCode? status = null, bool retryable = false,
    bool networkUnavailable = false, TimeSpan? retryAfter = null, bool fileUnavailable = false, bool needsReconnect = false,
    Exception? innerException = null, bool confirmedItemUnavailable = false) : Exception(message, innerException)
{
    public HttpStatusCode? Status { get; } = status;
    public bool Retryable { get; } = retryable;
    public bool NetworkUnavailable { get; } = networkUnavailable;
    public TimeSpan? RetryAfter { get; } = retryAfter;
    public bool FileUnavailable { get; } = fileUnavailable;
    public bool ConfirmedItemUnavailable { get; } = confirmedItemUnavailable;
    public bool NeedsReconnect { get; } = needsReconnect;
}

internal static class DriveRetry
{
    private const int MaxAttempts = 3;
    private static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(5);

    public static async Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken cancellationToken)
    {
        for (int attempt = 1; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return await RunAttemptAsync(operation, cancellationToken).ConfigureAwait(false);
            }
            catch (DriveException exception) when (exception.Retryable && attempt < MaxAttempts &&
                !(exception.RetryAfter > MaxWait))
            {
                TimeSpan backoff = TimeSpan.FromMilliseconds(250 * attempt + Random.Shared.Next(125));
                TimeSpan delay = exception.RetryAfter is { } retryAfter && retryAfter > backoff ? retryAfter : backoff;
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static async Task<T> RunAttemptAsync<T>(Func<CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken)
    {
        try
        {
            return await operation(cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException exception) when (exception.HttpRequestError is
            HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw Unavailable(exception);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw Unavailable(exception);
        }
        catch (HttpRequestException exception) when (exception.HttpRequestError == HttpRequestError.ResponseEnded)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new DriveException("Phản hồi từ Google Drive bị gián đoạn. Hãy thử lại.", retryable: true,
                innerException: exception);
        }
    }

    public static bool IsTemporaryStatus(HttpStatusCode status) => status is HttpStatusCode.RequestTimeout or
        HttpStatusCode.InternalServerError or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or
        HttpStatusCode.GatewayTimeout;

    private static DriveException Unavailable(Exception innerException) => new(
        "Không kết nối được với Google Drive. Hãy kiểm tra mạng rồi thử lại.", retryable: true,
        networkUnavailable: true, innerException: innerException);
}
