using System.Security.Cryptography;
using System.Text.Json;
using Aurelia.Audio;

namespace Aurelia.App.Drive;

internal sealed partial class DriveCache(string directory, long maxBytes = 1024L * 1024 * 1024)
{
    internal sealed record Usage(long Bytes, long Limit, long PinnedBytes = 0);

    internal sealed class CachedTrack(FileStream stream) : IDisposable
    {
        public string Path => stream.Name;
        public void Dispose() => stream.Dispose();
    }

    public async Task<CachedTrack> GetAsync(DriveTrack track, Func<CancellationToken, Task<HttpResponseMessage>> download,
        IProgress<double> progress, CancellationToken cancellationToken, bool keepOffline = false)
    {
        if (track.Size > maxBytes)
        {
            throw new DriveException("Bài này lớn hơn giới hạn bộ nhớ đệm của Aurelia.");
        }

        Directory.CreateDirectory(directory);
        using var cacheLock = LockCache();
        keepOffline |= ReadPin(PinPath(track)) is not null;
        string path = TrackPath(track);
        if (TryOpen(track) is { } existing)
        {
            return FinishOpen(track, existing, keepOffline, cancellationToken);
        }

        DeleteIfPresent(path);
        ReserveSpace(track.Size);
        string partialPath = Path.ChangeExtension(path, ".part");
        var file = await DriveRetry.RunAsync(async cancel =>
        {
            progress.Report(0);
            try
            {
                using var response = await download(cancel).ConfigureAwait(false);
                await using var source = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
                await DownloadFileAsync(source, partialPath, track, progress, cancel).ConfigureAwait(false);
                cancel.ThrowIfCancellationRequested();
                File.Move(partialPath, path);
                return OpenCachedTrack(path);
            }
            finally
            {
                DeleteIfPresent(partialPath);
            }
        }, cancellationToken).ConfigureAwait(false);
        return FinishOpen(track, file, keepOffline, cancellationToken);
    }

    public CachedTrack? TryOpen(DriveTrack track)
    {
        string path = TrackPath(track);
        if (!HasCachedCopy(track, path))
        {
            return null;
        }

        try
        {
            return OpenCachedTrack(path);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }

    public FileStream? TryOpenMetadata(DriveTrack track)
    {
        string path = TrackPath(track);
        if (!HasCachedCopy(track, path))
        {
            return null;
        }
        try
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }

    private static bool HasCachedCopy(DriveTrack track, string path)
    {
        var info = new FileInfo(path);
        return info.Exists && info.Length == track.Size;
    }

    public Usage Measure()
    {
        long used = 0;
        long pinned = 0;
        var protectedFiles = PinnedFiles();
        foreach (var file in CacheFiles())
        {
            try
            {
                long size = file.Length;
                used += size;
                if (protectedFiles.Contains(file.Name))
                {
                    pinned += size;
                }
            }
            catch (FileNotFoundException)
            {
                // A concurrent download can promote a partial file after enumeration.
            }
        }

        return new Usage(used, maxBytes, pinned);
    }

    public Usage Clear()
    {
        if (!Directory.Exists(directory))
        {
            return new Usage(0, maxBytes);
        }

        using var cacheLock = LockCache();
        var protectedFiles = PinnedFiles();
        foreach (var file in CacheFiles())
        {
            if (!protectedFiles.Contains(file.Name))
            {
                TryDeleteUnused(file);
            }
        }

        return Measure();
    }

    private string TrackPath(DriveTrack track)
    {
        return Path.Combine(directory, CacheKey(track.AccountId, track.FileId, track.Revision) + ".flac");
    }

    private static string CacheKey(params string[] parts) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(parts)));

    private IEnumerable<FileInfo> CacheFiles() => Directory.Exists(directory)
        ? new DirectoryInfo(directory).EnumerateFiles().Where(file =>
            file.Extension is ".flac" or ".part" &&
            Path.GetFileNameWithoutExtension(file.Name) is { Length: 64 } key && key.All(Uri.IsHexDigit))
        : [];

    private static async Task DownloadFileAsync(Stream source, string path, DriveTrack track, IProgress<double> progress,
        CancellationToken cancellationToken)
    {
        await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            bufferSize: 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var checksum = track.Md5 is null ? null : IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        var header = new byte[42];
        if (await ReadDownloadAsync(source, header, header.Length, cancellationToken).ConfigureAwait(false) != header.Length)
        {
            throw InterruptedDownload();
        }
        using (var flacHeader = new MemoryStream(header, writable: false))
        {
            TrackFormat.ReadFlac(flacHeader);
        }

        await file.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        checksum?.AppendData(header);
        var buffer = new byte[64 * 1024];
        long bytes = header.Length;
        int previousPercent = -1;
        int read;
        while ((read = await ReadDownloadAsync(source, buffer, 1, cancellationToken).ConfigureAwait(false)) > 0)
        {
            bytes += read;
            if (bytes > track.Size)
            {
                throw new DriveException("Kích thước file trên Drive đã đổi. Hãy phát lại để tải bản mới.");
            }

            checksum?.AppendData(buffer, 0, read);
            await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            int percent = (int)(100d * bytes / track.Size);
            if (percent != previousPercent)
            {
                progress.Report(percent);
                previousPercent = percent;
            }
        }

        if (bytes < track.Size)
        {
            throw InterruptedDownload();
        }

        if (checksum is not null &&
            !Convert.ToHexString(checksum.GetHashAndReset()).Equals(track.Md5, StringComparison.OrdinalIgnoreCase))
        {
            throw new DriveException("File tải về thiếu dữ liệu hoặc đã thay đổi trên Drive. Hãy thử lại.");
        }

        progress.Report(100);
    }

    private static async ValueTask<int> ReadDownloadAsync(Stream source, Memory<byte> buffer, int minimumBytes,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            return await source.ReadAtLeastAsync(buffer, minimumBytes, false, timeout.Token).ConfigureAwait(false);
        }
        catch (IOException exception)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw InterruptedDownload(exception);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw InterruptedDownload(exception);
        }
    }

    private static DriveException InterruptedDownload(Exception? cause = null) =>
        new("Tải bài từ Google Drive bị gián đoạn. Hãy kiểm tra mạng rồi thử lại.", retryable: true,
            networkUnavailable: cause is not null, innerException: cause);

    private FileStream LockCache()
    {
        try
        {
            return new FileStream(Path.Combine(directory, ".cache.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException exception) when (IsInUse(exception))
        {
            throw new DriveException("Một cửa sổ Aurelia khác đang tải bài. Hãy thử lại sau.");
        }
    }

    private void ReserveSpace(long bytes)
    {
        var files = CacheFiles().ToList();
        foreach (var file in files.Where(file => file.Extension == ".part"))
        {
            file.Delete();
        }

        var cachedFiles = files.Where(file => file.Extension == ".flac").OrderBy(file => file.LastWriteTimeUtc).ToList();
        var protectedFiles = PinnedFiles();
        long available = maxBytes - bytes;
        if (cachedFiles.Where(file => protectedFiles.Contains(file.Name)).Sum(file => file.Length) > available)
        {
            throw CacheIsFull();
        }
        long used = cachedFiles.Sum(file => file.Length);
        foreach (var file in cachedFiles)
        {
            if (used <= available)
            {
                break;
            }

            if (protectedFiles.Contains(file.Name))
            {
                continue;
            }

            long size = file.Length;
            if (TryDeleteUnused(file))
            {
                used -= size;
            }
        }

        if (used > available)
        {
            throw CacheIsFull();
        }
    }

    private static DriveException CacheIsFull() =>
        new("Bộ nhớ đệm đang đầy. Hãy bỏ giữ ngoại tuyến một bài hoặc đóng bài đang dùng rồi thử lại.");

    private static bool TryDeleteUnused(FileInfo file)
    {
        try
        {
            file.Delete();
            return true;
        }
        catch (IOException exception) when (IsInUse(exception))
        {
            return false;
        }
    }

    private static bool IsInUse(IOException exception) => (exception.HResult & 0xffff) is 32 or 33;

    private static CachedTrack OpenCachedTrack(string path)
    {
        try
        {
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
        }
        catch (IOException)
        {
            // Playback in another window can hold the file open without write access.
        }

        return new CachedTrack(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read));
    }

    private static void DeleteIfPresent(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }
}
