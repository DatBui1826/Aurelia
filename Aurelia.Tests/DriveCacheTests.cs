using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using Aurelia.App.Drive;
using Xunit;

namespace Aurelia.Tests;

public sealed class DriveCacheTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("Aurelia.Tests.");
    private readonly byte[] _audio = CreateFlacPayload();
    private readonly IProgress<double> _progress = new Progress<double>();

    private string CachePath => Path.Combine(_directory.FullName, "cache");
    private string LibraryPath => Path.Combine(_directory.FullName, "library.db");

    [Fact]
    public async Task ReopenedLibraryAndCacheReuseTheDownloadedTrack()
    {
        var track = Track("track");
        new DriveLibrary(LibraryPath).Save([track]);
        var cache = new DriveCache(CachePath);
        string path;
        using (var downloaded = await DownloadAsync(cache, track))
        {
            path = downloaded.Path;
        }

        var saved = Assert.Single(new DriveLibrary(LibraryPath).List());
        Assert.Equal(track, saved);
        var reopened = new DriveCache(CachePath);
        using var online = await reopened.GetAsync(saved, UnexpectedDownload, _progress, CancellationToken.None);
        using var offline = reopened.TryOpen(saved);

        Assert.Equal(path, online.Path);
        Assert.Equal(path, offline?.Path);
        Assert.Equal(_audio, File.ReadAllBytes(path));
        Assert.Null(reopened.TryOpen(saved with { Revision = "new-revision" }));
        Assert.Null(reopened.TryOpen(saved with { AccountId = "other-account" }));
    }

    [Fact]
    public async Task FullCacheEvictsTheLeastRecentlyUsedTrack()
    {
        var cache = new DriveCache(CachePath, maxBytes: _audio.Length * 2);
        var first = Track("first");
        var second = Track("second");
        var third = Track("third");
        string firstPath;
        using (var file = await DownloadAsync(cache, first))
        {
            firstPath = file.Path;
        }

        string secondPath;
        using (var file = await DownloadAsync(cache, second))
        {
            secondPath = file.Path;
        }

        var olderTime = DateTime.UtcNow.AddHours(-2);
        File.SetLastWriteTimeUtc(firstPath, olderTime);
        File.SetLastWriteTimeUtc(secondPath, olderTime.AddHours(1));
        using (var reopened = cache.TryOpen(first))
        {
            Assert.NotNull(reopened);
        }

        using var added = await DownloadAsync(cache, third);
        Assert.True(File.Exists(firstPath));
        Assert.False(File.Exists(secondPath));
        Assert.Equal(_audio.Length * 2, cache.Measure().Bytes);
    }

    [Fact]
    public async Task CacheFullOfOpenFilesRejectsAnotherDownloadAndKeepsTheOpenFile()
    {
        var cache = new DriveCache(CachePath, maxBytes: _audio.Length);
        var first = Track("first");
        using (var pinned = await DownloadAsync(cache, first))
        {
            var exception = await Assert.ThrowsAsync<DriveException>(() =>
                cache.GetAsync(Track("second"), UnexpectedDownload, _progress, CancellationToken.None));

            Assert.Contains("Bộ nhớ đệm đang đầy", exception.Message);
            Assert.Equal(_audio.Length, cache.Clear().Bytes);
            Assert.True(File.Exists(pinned.Path));
        }

        Assert.Equal(0, cache.Clear().Bytes);
        Assert.Null(cache.TryOpen(first));
    }

    [Fact]
    public async Task CancelledDownloadIsRemovedAndCanBeRetried()
    {
        var cache = new DriveCache(CachePath);
        var track = Track("track");
        using var cancellation = new CancellationTokenSource();
        var cancelDuringTransfer = new InlineProgress<double>(percent =>
        {
            if (percent is > 0 and < 100)
            {
                cancellation.Cancel();
            }
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            cache.GetAsync(track, RespondAsync, cancelDuringTransfer, cancellation.Token));

        Assert.Empty(Directory.EnumerateFiles(CachePath, "*.part"));
        Assert.Null(cache.TryOpen(track));
        Assert.Equal(0, cache.Measure().Bytes);
        using var retried = await DownloadAsync(cache, track);
        Assert.Equal(_audio, File.ReadAllBytes(retried.Path));
    }

    private DriveTrack Track(string id)
    {
        string checksum = Convert.ToHexString(MD5.HashData(_audio));
        return new DriveTrack("account", id, id + ".flac", _audio.Length, checksum, checksum);
    }

    private Task<DriveCache.CachedTrack> DownloadAsync(DriveCache cache, DriveTrack track) =>
        cache.GetAsync(track, RespondAsync, _progress, CancellationToken.None);

    private Task<HttpResponseMessage> RespondAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(_audio) });
    }

    private static Task<HttpResponseMessage> UnexpectedDownload(CancellationToken _) =>
        throw new InvalidOperationException("The cache should not request another download.");

    private static byte[] CreateFlacPayload()
    {
        // The cache checks the STREAMINFO header and checksum. It does not decode audio frames.
        var bytes = new byte[128 * 1024];
        "fLaC"u8.CopyTo(bytes);
        bytes[4] = 0x80;
        bytes[7] = 34;
        uint fields = (96000u << 12) | (1u << 9) | (23u << 4);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(18), fields);
        return bytes;
    }

    public void Dispose() => _directory.Delete(recursive: true);

    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
