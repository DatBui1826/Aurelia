using Aurelia.App;
using Xunit;

namespace Aurelia.Tests;

public sealed class LocalPlaylistStoreTests
{
    [Fact]
    public void SupportsCreateRenameAddTrackAndDelete()
    {
        var folder = Directory.CreateTempSubdirectory();
        string file = Path.Combine(folder.FullName, "local-playlists.json");
        try
        {
            var store = new LocalPlaylistStore(file);
            var created = store.Create("Chill Đêm", [@"C:\Music\A.flac"]);
            Assert.NotNull(created);
            Assert.Null(store.Create("chill đêm", []));

            var added = store.AddTrack(created!.Id, @"C:\Music\B.flac");
            Assert.NotNull(added);
            Assert.Equal(2, added!.TrackPaths.Count);

            var renamed = store.Update(created.Id, "Nhạc Đêm", added.TrackPaths);
            Assert.NotNull(renamed);
            Assert.Equal("Nhạc Đêm", renamed!.Name);

            Assert.True(store.Delete(created.Id));
            Assert.Empty(store.ReadAll());
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void GroupsLocalTracksByGenreTags()
    {
        LocalFolderTrack[] tracks =
        [
            new(@"C:\Music\1.flac", "1.flac", TagTitle: "A", GenreTags: "Hip-Hop\u001fRap"),
            new(@"C:\Music\2.flac", "2.flac", TagTitle: "B", GenreTags: "Rap"),
            new(@"C:\Music\3.flac", "3.flac", TagTitle: "C", GenreTags: "Jazz"),
        ];

        var genres = LocalPlaylistStore.GroupByGenre(tracks);
        Assert.Equal("Rap", genres[0].Name);
        Assert.Equal(2, genres[0].Tracks.Count);
        Assert.Equal(3, genres.Count);
    }

    [Fact]
    public void FormatsAndParsesUtf8M3u8WithRelativePathsAndDeduplication()
    {
        string[] paths = [@"D:\Music\Nhạc Việt\Bài Một.flac", @"D:\Music\US-UK\Track Two.flac"];
        string m3u8 = LocalPlaylistStore.FormatM3u8("Đêm Khuya", paths, p => Path.GetFileNameWithoutExtension(p));

        Assert.Contains("#EXTM3U", m3u8);
        Assert.Contains("#PLAYLIST:Đêm Khuya", m3u8);
        Assert.Contains("#EXTINF:-1,Bài Một", m3u8);

        string mixed = $"\uFEFF#EXTM3U\n#EXTINF:200,Test\nSub\\Song.flac\n\n{paths[0]}\n{paths[0]}\n";
        string[] parsed = LocalPlaylistStore.ParseM3u8(mixed, @"D:\Playlists");

        Assert.Equal(2, parsed.Length);
        Assert.Equal(@"D:\Playlists\Sub\Song.flac", parsed[0]);
        Assert.Equal(paths[0], parsed[1]);
    }
}
