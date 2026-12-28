using Aurelia.App;
using Xunit;

namespace Aurelia.Tests;

public sealed class LocalLibraryFilterTests
{
    private static readonly DateTime T1 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime T2 = new(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime T3 = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void SortsByNameAndModifiedDateNewestOrOldest()
    {
        LocalFolderTrack[] tracks =
        [
            new(@"C:\Music\C.flac", "C.flac", TagTitle: "Chuyến Xe", LastWriteTimeUtc: T2, BitsPerSample: 24, SampleRate: 96000),
            new(@"C:\Music\A.flac", "A.flac", TagTitle: "Ánh Đèn", LastWriteTimeUtc: T1, BitsPerSample: 16, SampleRate: 44100),
            new(@"C:\Music\B.flac", "B.flac", TagTitle: "Biển Đêm", LastWriteTimeUtc: T3, BitsPerSample: 24, SampleRate: 192000),
        ];

        var byName = LocalLibraryFilter.Apply(tracks, sort: LocalLibrarySort.NameAsc);
        Assert.Equal(["Ánh Đèn", "Biển Đêm", "Chuyến Xe"], byName.Select(t => t.DisplayTitle).ToArray());

        var newest = LocalLibraryFilter.Apply(tracks, sort: LocalLibrarySort.ModifiedNewest);
        Assert.Equal(["Biển Đêm", "Chuyến Xe", "Ánh Đèn"], newest.Select(t => t.DisplayTitle).ToArray());

        var oldest = LocalLibraryFilter.Apply(tracks, sort: LocalLibrarySort.ModifiedOldest);
        Assert.Equal(["Ánh Đèn", "Chuyến Xe", "Biển Đêm"], oldest.Select(t => t.DisplayTitle).ToArray());

        var hiRes = LocalLibraryFilter.Apply(tracks, hiResOnly: true, sort: LocalLibrarySort.QualityDesc);
        Assert.Equal(["Biển Đêm", "Chuyến Xe"], hiRes.Select(t => t.DisplayTitle).ToArray());
    }

    [Fact]
    public void GroupsAlbumsAndSupportsVietnameseDiacriticInsensitiveSearch()
    {
        LocalFolderTrack[] tracks =
        [
            new(@"C:\Music\1.flac", "1.flac", TagTitle: "Chuyến Xe", Artist: "Hải Đăng", Album: "Sân Ga", LastWriteTimeUtc: T1),
            new(@"C:\Music\2.flac", "2.flac", TagTitle: "Đèn Phố", Artist: "Hải Đăng", Album: "Sân Ga", LastWriteTimeUtc: T3),
            new(@"C:\Music\3.flac", "3.flac", TagTitle: "Sương Mờ", Artist: "Minh An", Album: "Đêm Mưa", LastWriteTimeUtc: T2),
        ];

        var albums = LocalLibraryFilter.GroupAlbums(tracks, LocalLibrarySort.ModifiedNewest);
        Assert.Equal(["Sân Ga", "Đêm Mưa"], albums.Select(a => a.Title).ToArray());
        Assert.Equal(2, albums[0].Rows.Count);
        Assert.Equal("FLAC", albums[0].CoverQuality);

        var searched = LocalLibraryFilter.Apply(tracks, query: "chuyen xe");
        Assert.Single(searched);
        Assert.Equal("Chuyến Xe", searched[0].DisplayTitle);
    }

    [Fact]
    public void ListsAndFiltersByTopLevelSubfolder()
    {
        LocalFolderTrack[] tracks =
        [
            new(@"D:\Music\Nhạc Việt\a.flac", @"Nhạc Việt\a.flac", TagTitle: "Bài Việt"),
            new(@"D:\Music\Nhạc nước ngoài\Album\b.flac", @"Nhạc nước ngoài\Album\b.flac", TagTitle: "Foreign Song"),
            new(@"D:\Music\JPOP&KPOP\c.flac", @"JPOP&KPOP\c.flac", TagTitle: "JPop Song"),
            new(@"D:\Music\loose.flac", "loose.flac", TagTitle: "Root Song"),
        ];

        var folders = LocalLibraryFilter.ListSubfolders(tracks);
        Assert.Equal(3, folders.Length);
        Assert.Contains("Nhạc Việt", folders);
        Assert.Contains("Nhạc nước ngoài", folders);
        Assert.Contains("JPOP&KPOP", folders);

        var onlyForeign = LocalLibraryFilter.Apply(tracks, subfolder: "Nhạc nước ngoài");
        Assert.Single(onlyForeign);
        Assert.Equal("Foreign Song", onlyForeign[0].DisplayTitle);

        var onlyRoot = LocalLibraryFilter.Apply(tracks, subfolder: "");
        Assert.Single(onlyRoot);
        Assert.Equal("Root Song", onlyRoot[0].DisplayTitle);
    }
}
