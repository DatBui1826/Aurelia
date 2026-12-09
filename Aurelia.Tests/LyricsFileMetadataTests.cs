using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Aurelia.App;
using Aurelia.App.Drive;
using Aurelia.Audio;
using Microsoft.Data.Sqlite;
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
    public void IndexesActualFlacTagsAndFindsThemAfterReopeningAnExistingLibrary()
    {
        var directory = Directory.CreateTempSubdirectory("Aurelia.LibraryTags.");
        try
        {
            string database = Path.Combine(directory.FullName, "library.db");
            var track = new DriveTrack("account-a", "shared-id", "download-042.flac", 100, "rev-a", null);
            using (var legacy = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString()))
            {
                legacy.Open();
                using var command = legacy.CreateCommand();
                command.CommandText = """
                    CREATE TABLE tracks (account_id TEXT NOT NULL, file_id TEXT NOT NULL, name TEXT NOT NULL,
                    size INTEGER NOT NULL, revision TEXT NOT NULL, md5 TEXT, PRIMARY KEY (account_id, file_id));
                    INSERT INTO tracks VALUES ('account-a', 'shared-id', 'download-042.flac', 100, 'rev-a', NULL);
                    """;
                command.ExecuteNonQuery();
            }

            var library = new DriveLibrary(database);
            var initial = Assert.Single(library.List());
            Assert.Equal(track, initial.Track);
            Assert.Null(initial.Format);
            Assert.Equal(track.Name, initial.Label);
            WithFlac(["TITLE=Đêm Trắng", "ARTIST=Hai Mùa", "ARTIST=Hạ Vũ", "ALBUM=Thành Phố", "GENRE= Jazz ", "GENRE=jazz", "GENRE=Indie"], path =>
                Assert.NotNull(library.IndexAudioTags(track, path)));

            var reopened = new DriveLibrary(database);
            var otherAccount = track with { AccountId = "account-b" };
            reopened.Save([otherAccount]);
            var filter = new DriveLibraryFilter(reopened.List());
            var found = Assert.Single(filter.Apply("dem trang vu thanh pho"));
            Assert.Equal(track, found.Track);
            Assert.Equal(new DriveAudioFormat(24, 96000, TimeSpan.FromSeconds(8)), found.Format);
            Assert.Equal("Đêm Trắng · Hai Mùa, Hạ Vũ · Thành Phố", found.Label);
            Assert.True(found.GenresIndexed);
            Assert.Equal(["Jazz", "Indie"], found.Tags!.Genres);
            Assert.False(reopened.List().Single(row => row.Track.Id == otherAccount.Id).GenresIndexed);
            Assert.Equal(found.Tags, reopened.IndexAudioTags(track, Path.Combine(directory.FullName, "missing.flac")));
            Assert.Equal(2, filter.Apply("download-042").Count);

            var current = track with { Revision = "rev-b" };
            reopened.Save([current]);
            WithFlac(["TITLE=Đêm Trắng"], path => Assert.Null(reopened.IndexAudioTags(track, path)));
            Assert.Empty(new DriveLibraryFilter(reopened.List()).Apply("dem trang"));
            Assert.All(reopened.List(), row => Assert.Null(row.Format));
            Assert.All(reopened.List(), row => Assert.False(row.GenresIndexed));
            Assert.Equal(track.Name, new DriveLibraryFilter(reopened.List()).Find(track.Id)?.Label);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void UpdatesLegacyAlbumTagsForTheSameRevisionAndKeepsTheUpgradeAfterReopening()
    {
        var directory = Directory.CreateTempSubdirectory("Aurelia.AlbumTags.");
        try
        {
            string database = Path.Combine(directory.FullName, "library.db");
            var track = new DriveTrack("account", "file", "audio.flac", 100, "rev-a", null);
            using (var legacy = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString()))
            {
                legacy.Open();
                using var command = legacy.CreateCommand();
                command.CommandText = """
                    CREATE TABLE tracks (account_id TEXT NOT NULL, file_id TEXT NOT NULL, name TEXT NOT NULL,
                        size INTEGER NOT NULL, revision TEXT NOT NULL, md5 TEXT, PRIMARY KEY (account_id, file_id));
                    CREATE TABLE drive_audio_tags (account_id TEXT NOT NULL, file_id TEXT NOT NULL, revision TEXT NOT NULL,
                        title TEXT, artist TEXT, album TEXT, PRIMARY KEY (account_id, file_id));
                    INSERT INTO tracks VALUES ('account', 'file', 'audio.flac', 100, 'rev-a', NULL);
                    INSERT INTO drive_audio_tags VALUES ('account', 'file', 'rev-a', 'Bài thử', 'Ca sĩ', 'Album');
                    """;
                command.ExecuteNonQuery();
            }

            var library = new DriveLibrary(database);
            Assert.Equal("Album", Assert.Single(library.List()).Tags?.Album);
            WithFlac(["TITLE=Bài thử", "ARTIST=Ca sĩ", "ALBUM=Album", "ALBUMARTIST=Nhiều nghệ sĩ", "DISCNUMBER=2/3", "TRACKNUMBER=10/12"],
                path => Assert.NotNull(library.IndexAudioTags(track, path)));

            var reopened = new DriveLibrary(database);
            var expected = new AudioFileTags("Bài thử", "Ca sĩ", "Album", "Nhiều nghệ sĩ", 2, 10);
            Assert.Equal(expected, Assert.Single(reopened.List()).Tags);
            Assert.Equal(expected, reopened.IndexAudioTags(track, Path.Combine(directory.FullName, "missing.flac")));

            reopened.Save([track with { Revision = "rev-b" }]);
            Assert.Null(Assert.Single(reopened.List()).Tags);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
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
    public void MalformedFlacCommentDoesNotBlockMetadataFallback()
    {
        var directory = Directory.CreateTempSubdirectory("Aurelia.BadTags.");
        try
        {
            byte[] bytes = CreateFlac([]);
            // Declare one comment without appending its length or payload.
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(bytes.Length - sizeof(int)), 1);
            string path = Path.Combine(directory.FullName, "bad-comment.flac");
            File.WriteAllBytes(path, bytes);
            var track = new DriveTrack("account", "file", "Bài thử - Ca sĩ.flac", bytes.Length, "rev", null);
            var library = new DriveLibrary(Path.Combine(directory.FullName, "library.db"));
            library.Save([track]);

            Assert.Null(library.IndexAudioTags(track, path));
            Assert.Equal(track.Name, Assert.Single(library.List()).Label);
            Assert.Equal(new LyricsQuery("Bài thử", "Ca sĩ"), LyricsFileMetadata.Read(path, track.Name).Query);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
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
