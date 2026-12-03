namespace Aurelia.App.Drive;

internal sealed class DrivePlayback(DriveClient drive, DriveLibrary library, DriveCache cache)
{
    internal sealed record PreparedTrack(DriveTrack Track, DriveCache.CachedTrack File, bool Offline, AudioFileTags? Tags);

    public async Task<PreparedTrack> PrepareAsync(DriveTrack selected, Action<DriveTrack> onDownloadStarting,
        IProgress<double> progress, CancellationToken cancellationToken, bool keepOffline = false)
    {
        try
        {
            var (current, token) = await drive.CheckTrackAsync(selected, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (current != selected)
            {
                library.Save([current]);
            }

            // GetAsync invokes the downloader only after a cache miss. Prefetch once even if Drive retries.
            Action<DriveTrack>? prepareDownload = onDownloadStarting;
            var file = await cache.GetAsync(current, cancel =>
            {
                prepareDownload?.Invoke(current);
                prepareDownload = null;
                return drive.OpenDownloadAsync(current, token, cancel);
            },
            progress, cancellationToken, keepOffline).ConfigureAwait(false);
            try
            {
                library.SetOfflineBlocked(current, blocked: false);
            }
            catch
            {
                file.Dispose();
                throw;
            }
            return WithAudioTags(current, file, offline: false, cancellationToken);
        }
        catch (DriveException exception) when (exception.NetworkUnavailable)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await drive.HasSavedConnectionAsync(selected.AccountId, cancellationToken).ConfigureAwait(false) &&
                library.FindOfflineTrack(selected) is { } offline &&
                PrepareOffline(offline, keepOffline, cancellationToken) is { } saved)
            {
                return saved;
            }

            throw new DriveException("Không kết nối được với Google Drive và bài này chưa có bản tải có thể phát ngoại tuyến.",
                innerException: exception);
        }
        catch (DriveException exception) when (exception.FileUnavailable)
        {
            library.SetOfflineBlocked(selected, blocked: true);
            throw;
        }
    }

    private PreparedTrack? PrepareOffline(DriveTrack track, bool keepOffline, CancellationToken cancellationToken)
    {
        if (Open(track) is { } current)
        {
            return WithAudioTags(track, current, offline: true, cancellationToken);
        }

        return cache.GetPinnedTrack(track) is { } pinned && Open(pinned) is { } file
            ? WithAudioTags(pinned, file, offline: true, cancellationToken) : null;

        DriveCache.CachedTrack? Open(DriveTrack candidate) => keepOffline
            ? cache.TryPinExisting(candidate, cancellationToken) : cache.TryOpen(candidate);
    }

    private PreparedTrack WithAudioTags(DriveTrack track, DriveCache.CachedTrack file, bool offline, CancellationToken cancellationToken)
    {
        try
        {
            return new PreparedTrack(track, file, offline, library.IndexAudioTags(track, file.Path, cancellationToken));
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }
}
