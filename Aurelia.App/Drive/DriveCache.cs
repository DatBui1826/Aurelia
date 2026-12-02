using System.Security.Cryptography;
using System.Text.Json;
using Aurelia.Audio;

namespace Aurelia.App.Drive;

internal sealed class DriveCache(string directory, long maxBytes = 1024L * 1024 * 1024)
{
    internal sealed class CachedTrack(FileStream stream) : IDisposable
    {
        public string Path => stream.Name;
        public void Dispose() => stream.Dispose();
    }

    public async Task<CachedTrack> GetAsync(DriveTrack track, Func<CancellationToken, Task<HttpResponseMessage>> download,
        IProgress<double> progress, CancellationToken cancellationToken)
    {
        if (track.Size > maxBytes)
        {
            throw new DriveException("Bài này lớn hơn giới hạn bộ nhớ đệm của Aurelia.");
        }

        Directory.CreateDirectory(directory);
        using var cacheLock = LockCache();
        string key = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new[] { track.AccountId, track.FileId, track.Revision })));
        string path = Path.Combine(directory, key + ".flac");
        var existing = new FileInfo(path);
        if (existing.Exists && existing.Length == track.Size)
        {
            return OpenCachedTrack(path);
        }

        DeleteIfPresent(path);
        ReserveSpace(track.Size);
        string partialPath = Path.Combine(directory, key + ".part");
        try
        {
            using var response = await download(cancellationToken).ConfigureAwait(false);
            await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await DownloadFileAsync(source, partialPath, track, progress, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(partialPath, path);
            return OpenCachedTrack(path);
        }
        finally
        {
            DeleteIfPresent(partialPath);
        }
    }

    private static async Task DownloadFileAsync(Stream source, string path, DriveTrack track, IProgress<double> progress,
        CancellationToken cancellationToken)
    {
        await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            bufferSize: 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var checksum = track.Md5 is null ? null : IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        var header = new byte[42];
        await source.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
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
        while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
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

        if (bytes != track.Size || checksum is not null &&
            !Convert.ToHexString(checksum.GetHashAndReset()).Equals(track.Md5, StringComparison.OrdinalIgnoreCase))
        {
            throw new DriveException("File tải về thiếu dữ liệu hoặc đã thay đổi trên Drive. Hãy thử lại.");
        }

        progress.Report(100);
    }

    private FileStream LockCache()
    {
        try
        {
            return new FileStream(Path.Combine(directory, ".cache.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            throw new DriveException("Một cửa sổ Aurelia khác đang tải bài. Hãy thử lại sau.");
        }
    }

    private void ReserveSpace(long bytes)
    {
        foreach (var file in Directory.EnumerateFiles(directory, "*.part"))
        {
            DeleteIfPresent(file);
        }

        var cachedFiles = new DirectoryInfo(directory).EnumerateFiles("*.flac")
            .OrderBy(file => file.LastWriteTimeUtc).ToList();
        long used = cachedFiles.Sum(file => file.Length);
        foreach (var file in cachedFiles)
        {
            if (used <= maxBytes - bytes)
            {
                break;
            }

            long size = file.Length;
            try
            {
                file.Delete();
                used -= size;
            }
            catch (IOException)
            {
                // Another window may be playing this file. Keep it and try the next one.
            }
        }

        if (used > maxBytes - bytes)
        {
            throw new DriveException("Bộ nhớ đệm đang đầy. Hãy đóng bài đang dùng rồi thử lại.");
        }
    }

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
