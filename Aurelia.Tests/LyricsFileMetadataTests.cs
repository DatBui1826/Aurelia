using System.Net;
using System.Security.Cryptography;
using System.Text;
using Aurelia.App;
using Aurelia.App.Drive;
using Aurelia.Audio;
using Xunit;

namespace Aurelia.Tests;

public sealed class LyricsFileMetadataTests
{
    [Theory]
    [InlineData("LYRICS")]
    [InlineData("SYNCEDLYRICS")]
    [InlineData("UNSYNCEDLYRICS")]
    public void ReadsTimedVietnameseLyricsFromAFlacTag(string field)
    {
        WithFlac([$"{field}=[offset:+100]\n[00:01.00]Một dòng\n[00:05.25]Dòng thứ hai"], path =>
        {
            var embedded = Assert.IsType<EmbeddedLyrics>(LyricsFileMetadata.Read(path, "Bài mẫu.flac").Embedded);
            var timed = Assert.IsType<LrcLyrics>(embedded.Timed);

            Assert.Equal("Một dòng", timed.Lines[0].Text);
            Assert.Equal(1, timed.FindActiveLine(TimeSpan.FromMilliseconds(5_150)));
            Assert.Equal(TimeSpan.FromMilliseconds(5_150), timed.GetSeekPosition(timed.Lines[1]));
        });
    }

    [Fact]
    public void PrefersTimedLyricsWhenTheFileAlsoContainsPlainLyrics()
    {
        WithFlac(["LYRICS=Lời thường", "UNSYNCEDLYRICS=[00:02.00]Lời đồng bộ"], path =>
        {
            var embedded = Assert.IsType<EmbeddedLyrics>(LyricsFileMetadata.Read(path, "Bài mẫu.flac").Embedded);

            Assert.Equal("Lời đồng bộ", Assert.Single(embedded.Timed!.Lines).Text);
        });
    }

    [Fact]
    public void PreservesPlainWordsWhenTheFieldContainsAnEmptyTimingCue()
    {
        WithFlac(["LYRICS=[offset:100]\r\nThành phố\r\n[00:04]\r\nVề đêm"], path =>
        {
            var embedded = Assert.IsType<EmbeddedLyrics>(LyricsFileMetadata.Read(path, "Bài mẫu.flac").Embedded);

            Assert.Null(embedded.Timed);
            Assert.Equal("Thành phố\nVề đêm", embedded.Plain);
        });
    }

    [Fact]
    public void ReadsPlainLyricsWhenAnExplicitSyncedTagHasNoValidTimestamps()
    {
        WithFlac(["SYNCEDLYRICS=[00:99]Mốc lỗi", "UNSYNCEDLYRICS=Thành phố\nVề đêm"], path =>
        {
            var embedded = Assert.IsType<EmbeddedLyrics>(LyricsFileMetadata.Read(path, "Bài mẫu.flac").Embedded);

            Assert.Null(embedded.Timed);
            Assert.Equal("Thành phố\nVề đêm", embedded.Plain);
        });
    }

    [Theory]
    [InlineData("SYNCEDLYRICS", "Lời thường từ tag đồng bộ", "Lời thường từ tag đồng bộ")]
    [InlineData("UNSYNCEDLYRICS", "Lời thường đúng tag", "Lời thường đúng tag")]
    public void AcceptsPlainTextInTheSyncedFieldAsALastFallback(string field, string text, string expected)
    {
        string[] fields = field == "SYNCEDLYRICS"
            ? [$"{field}={text}"] : ["SYNCEDLYRICS=Lời thường từ tag đồng bộ", $"{field}={text}"];
        WithFlac(fields, path =>
        {
            var embedded = Assert.IsType<EmbeddedLyrics>(LyricsFileMetadata.Read(path, "Bài mẫu.flac").Embedded);

            Assert.Null(embedded.Timed);
            Assert.Equal(expected, embedded.Plain);
        });
    }

    [Theory]
    [InlineData("LYRICS")]
    [InlineData("SYNCEDLYRICS")]
    public void IgnoresFieldsThatContainOnlyMalformedTimedLyrics(string field)
    {
        WithFlac([$"{field}=[offset:100]\n[00:99]Mốc lỗi"], path =>
            Assert.Null(LyricsFileMetadata.Read(path, "Bài mẫu.flac").Embedded));
    }

    [Fact]
    public void KeepsTheSearchQueryWhenFlacHasNoUsableLyrics()
    {
        WithFlac(["TITLE=Bài thử", "ARTIST=Ca sĩ", "ALBUM=Album thử", "SYNCEDLYRICS=[00:04]"], path =>
        {
            var metadata = LyricsFileMetadata.Read(path, "Bài mẫu.flac");

            Assert.Null(metadata.Embedded);
            Assert.Equal(new LyricsQuery("Bài thử", "Ca sĩ", "Album thử"), metadata.Query);
        });
    }

    [Fact]
    public void UsesTheFileNameWhenTheTagsCannotBeRead()
    {
        string missingPath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.flac");

        var metadata = LyricsFileMetadata.Read(missingPath, "Bài thử - Ca sĩ.flac");

        Assert.Null(metadata.Embedded);
        Assert.Equal(new LyricsQuery("Bài thử", "Ca sĩ"), metadata.Query);
    }

    [Fact]
    public async Task ReadsEmbeddedLyricsFromAReopenedDriveCache()
    {
        var directory = Directory.CreateTempSubdirectory("Aurelia.Lyrics.");
        try
        {
            byte[] bytes = CreateFlac(["LYRICS=[00:04.00]Lời trong file Drive"]);
            string md5 = Convert.ToHexString(MD5.HashData(bytes));
            var track = new DriveTrack("account", "id", "Bài mẫu.flac", bytes.Length, md5, md5);
            var cache = new DriveCache(directory.FullName);
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
            string path;
            using (var downloaded = await cache.GetAsync(track, _ => Task.FromResult(response),
                       new Progress<double>(), CancellationToken.None))
            {
                path = downloaded.Path;
            }

            using var file = Assert.IsType<DriveCache.CachedTrack>(new DriveCache(directory.FullName).TryOpen(track));
            var embedded = Assert.IsType<EmbeddedLyrics>(LyricsFileMetadata.Read(file.Path, track.Name).Embedded);

            Assert.Equal(path, file.Path);
            Assert.Equal(new LrcLine(TimeSpan.FromSeconds(4), "Lời trong file Drive"), Assert.Single(embedded.Timed!.Lines));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static void WithFlac(string[] fields, Action<string> test)
    {
        string path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.flac");
        try
        {
            File.WriteAllBytes(path, CreateFlac(fields));
            test(path);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static byte[] CreateFlac(string[] fields)
    {
        // TagLib only reads metadata. Supply a FLAC STREAMINFO block and raw Vorbis comments.
        byte[] header = Convert.FromHexString("664C6143000000221000100000030B00070F17700370000BB8006996D169866F1915851010410B628884");
        using var metadata = new MemoryStream();
        using var writer = new BinaryWriter(metadata, Encoding.UTF8, leaveOpen: true);
        WriteComment(writer, "Aurelia tests");
        writer.Write(fields.Length);
        foreach (string field in fields)
        {
            WriteComment(writer, field);
        }

        int length = (int)metadata.Length;
        byte[] commentHeader = [0x84, (byte)(length >> 16), (byte)(length >> 8), (byte)length];
        using var file = new MemoryStream();
        file.Write(header);
        file.Write(commentHeader);
        metadata.WriteTo(file);
        return file.ToArray();
    }

    private static void WriteComment(BinaryWriter writer, string value)
    {
        byte[] text = Encoding.UTF8.GetBytes(value);
        writer.Write(text.Length);
        writer.Write(text);
    }
}
