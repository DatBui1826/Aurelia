using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Aurelia.Audio;

namespace Aurelia.App.Drive;

internal static partial class DriveFileDownload
{
    public static Task<string> SaveToFolderAsync(DriveTrack track, string folder,
        Func<CancellationToken, Task<HttpResponseMessage>> download, IProgress<double> progress, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(folder))
        {
            throw new DriveException("Không tìm thấy thư mục đã chọn. Vào Trên máy để chọn lại thư mục.");
        }

        string stem = DestinationStem(track.Name);
        return DriveRetry.RunAsync(async cancel =>
        {
            string partial = Path.Combine(folder, $".aurelia-{Guid.NewGuid():N}.part");
            try
            {
                progress.Report(0);
                using var response = await download(cancel).ConfigureAwait(false);
                await using var source = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
                await WriteVerifiedAsync(source, partial, track, progress, cancel).ConfigureAwait(false);
                byte[]? checksum = null;
                for (int number = 1; number <= 1000; number++)
                {
                    cancel.ThrowIfCancellationRequested();
                    string name = number == 1 ? $"{stem}.flac" : $"{stem} ({number}).flac";
                    string target = Path.Combine(folder, name);
                    try
                    {
                        File.Move(partial, target);
                        return target;
                    }
                    catch (IOException) when (File.Exists(target) || Directory.Exists(target))
                    {
                        if (await ReadExistingChecksumAsync(target, track.Size, cancel).ConfigureAwait(false) is { } existing)
                        {
                            checksum ??= await ReadChecksumAsync(partial, cancel).ConfigureAwait(false);
                            if (checksum.AsSpan().SequenceEqual(existing)) return target;
                        }
                    }
                }
                throw new DriveException("Thư mục có quá nhiều file trùng tên. Hãy chọn một thư mục khác.");
            }
            finally
            {
                if (File.Exists(partial)) File.Delete(partial);
            }
        }, cancellationToken);
    }

    private static async Task<byte[]?> ReadExistingChecksumAsync(string file, long size, CancellationToken cancellationToken)
    {
        try
        {
            var info = new FileInfo(file);
            return info.Exists && info.Length == size && (info.Attributes & FileAttributes.ReparsePoint) == 0
                ? await ReadChecksumAsync(file, cancellationToken).ConfigureAwait(false) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static async Task<byte[]> ReadChecksumAsync(string file, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(file);
        return await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
    }

    private static string DestinationStem(string name)
    {
        string stem = Path.GetFileNameWithoutExtension(name);
        char[] invalid = Path.GetInvalidFileNameChars();
        stem = new string(stem.Select(character => invalid.Contains(character) ? '_' : character).ToArray()).Trim(' ', '.');
        if (stem.Length == 0) stem = "Bài hát Drive";
        if (stem.Length > 120) stem = stem[..(char.IsHighSurrogate(stem[119]) ? 119 : 120)].TrimEnd(' ', '.');
        return ReservedDeviceName().IsMatch(stem) ? "_" + stem : stem;
    }

    [GeneratedRegex(@"^(?:CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|(?:COM|LPT)[1-9¹²³])(?:[. ]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ReservedDeviceName();

    public static async Task WriteVerifiedAsync(Stream source, string path, DriveTrack track, IProgress<double> progress,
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
                throw new DriveException("Kích thước file trên Drive đã đổi. Hãy thử lại để tải bản mới.");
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

}
