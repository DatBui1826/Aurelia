using Aurelia.App;
using Aurelia.App.Drive;
using Aurelia.Audio;
using Xunit;

namespace Aurelia.Tests;

public sealed class DriveLibraryFilterTests
{
    private static readonly DriveTrack Night = Track("account-a", "night", "02 - Đêm Thành Phố.flac");
    private static readonly DriveTrack Morning = Track("account-a", "morning", "03 - Bình Minh.flac");
    private static readonly DriveTrack OtherAccount = Track("account-b", "night", "01 - Đêm Thành Phố.flac");

    [Fact]
    public void LibraryCardsUseFilteredRowsAndDoNotMergeAlbumsAcrossAccounts()
    {
        var tags = new AudioFileTags("Đêm", "Ánh", "Hà Nội");
        DriveLibraryEntry[] rows =
        [
            new(Night, tags, new(24, 96000, TimeSpan.FromSeconds(123))),
            new(OtherAccount, tags with { Artist = "A\u0301NH" }, new(24, 96000, null)),
            new(Morning, tags, new(24, 48000, null)),
            new(Track("account-a", "unknown", "unknown.flac"))
        ];
        var library = new DriveLibraryFilter(rows);

        var highResolution = library.Apply("ha noi", hiResOnly: true);
        Assert.Equal(new[] { Night.Id, OtherAccount.Id }, highResolution.Select(row => row.Track.Id));
        Assert.Equal("2:03", highResolution[0].Length);
        var albums = library.GroupAlbums(highResolution);
        Assert.Equal(2, albums.Count);
        Assert.NotEqual(albums[0].Label, albums[1].Label);
        Assert.Equal(2, Assert.Single(DriveLibraryFilter.GroupArtists(highResolution)).Rows.Count);
        Assert.Contains(library.GroupAlbums(rows), card => card.Album is null && card.Rows[0].Format is null);
        Assert.Empty(library.Apply("ha noi", new HashSet<DriveTrackId> { Morning.Id }, hiResOnly: true));
    }

    [Fact]
    public void FolderSearchMatchesNamesWithoutAccentsAndDistinguishesDuplicateNamesById()
    {
        var first = new DriveFolder("account-a", "1First-Id", "Đêm Thành Phố");
        var second = new DriveFolder("account-a", "1Second_Id", first.Name);
        var unrelated = new DriveFolder("account-a", "1Morning", "Bình minh");
        DriveFolder[] folders = [first, second, unrelated];

        Assert.Equal(new[] { first, second }, DriveLibraryFilter.SearchFolders(folders, "  pho\tDEM thanh "));
        Assert.Equal(second, Assert.Single(DriveLibraryFilter.SearchFolders(folders, "1Second_Id dem")));
        Assert.Empty(DriveLibraryFilter.SearchFolders(folders, "demo khac"));
        Assert.Equal(folders, DriveLibraryFilter.SearchFolders(folders, " \t "));
    }

    [Fact]
    public void FolderWarningFilterCombinesWithNameAndIdSearch()
    {
        var healthy = new DriveFolder("account-a", "healthy-id", "Nhạc đêm");
        var warned = new DriveFolder("account-a", "warning-id", healthy.Name) { LastUnavailableCheckUtc = DateTimeOffset.UnixEpoch };
        var otherWarning = warned with { FolderId = "other-id", Name = "Bình minh" };
        DriveFolder[] folders = [healthy, warned, otherWarning];

        Assert.Equal(new[] { warned, otherWarning }, DriveLibraryFilter.SearchFolders(folders, "  ", onlyWarnings: true));
        Assert.Equal(warned, Assert.Single(DriveLibraryFilter.SearchFolders(folders, "dem Nhạc", onlyWarnings: true)));
        Assert.Empty(DriveLibraryFilter.SearchFolders(folders, "healthy-id", onlyWarnings: true));
        Assert.Equal(healthy, Assert.Single(DriveLibraryFilter.SearchFolders(folders, "healthy-id")));
    }

    [Theory]
    [InlineData("dem thanh pho")]
    [InlineData("  PHỐ\tđÊm  ")]
    [InlineData("Đe\u0302m Thành")]
    public void MatchesVietnameseAcrossCaseAccentsAndTokenOrder(string query)
    {
        var filter = MakeFilter(OtherAccount, Night, Morning);

        Assert.Equal(new[] { OtherAccount, Night }, filter.Apply(query).Select(row => row.Track));
    }

    [Fact]
    public void MatchesEveryTermAndReturnsNoRowsWhenAMatchIsMissing()
    {
        var filter = MakeFilter(Night, Morning);

        Assert.Empty(filter.Apply("dem binh"));
        Assert.Equal(new[] { Night, Morning }, filter.Apply("  ").Select(row => row.Track));
    }

    [Fact]
    public void APartialUtf16InputDuringEditingDoesNotBreakSearch()
    {
        var filter = MakeFilter(Night);

        Assert.Empty(filter.Apply("\uD800"));
    }

    [Fact]
    public void ATagThatCannotBeNormalizedDoesNotHideOtherTracks()
    {
        var unusual = new DriveLibraryEntry(Night, new(null, "Ca sĩ", "Album \uFFFE"));
        var ordinary = new DriveLibraryEntry(Morning, new(null, "Ca sĩ", "Album thường"));

        var filter = new DriveLibraryFilter([unusual, ordinary]);

        Assert.Equal(2, filter.Albums.Count);
        Assert.Equal(ordinary, Assert.Single(filter.Apply("binh minh")));
    }

    [Fact]
    public void CombinesSearchWithPinsAndUsesTheAccountAndFileIdAcrossRevisions()
    {
        var renamed = Night with { Revision = "new", Name = "02 - Đêm Mưa.flac" };
        var filter = MakeFilter(OtherAccount, renamed, Morning);
        var pinned = new HashSet<DriveTrackId> { Night.Id, Morning.Id };

        Assert.Equal(renamed, Assert.Single(filter.Apply("dem", pinned)).Track);
        Assert.Equal(renamed, filter.Find(Night.Id)?.Track);
        Assert.Equal(new[] { renamed, Morning }, filter.Apply("", pinned).Select(row => row.Track));
        Assert.Empty(filter.Apply("", new HashSet<DriveTrackId>()));
    }

    [Fact]
    public void AlbumUsesAlbumArtistAcrossPerformersAndKeepsOtherArtistsAndAccountsSeparate()
    {
        var first = new DriveLibraryEntry(Night, new("Đêm", "Hạ Vũ", "Thành Phố", AlbumArtist: "Hai Mùa"));
        var next = new DriveLibraryEntry(Morning, new("Sáng", "Khách mời", "THÀNH PHỐ", AlbumArtist: "HAI MÙA"));
        var otherArtist = first with { Track = Night with { FileId = "different-artist" }, Tags = new("Đêm", "Hạ Vũ", "Thành Phố") };
        var otherAccount = first with { Track = OtherAccount };
        var untagged = new DriveLibraryEntry(Night with { FileId = "no-tags" });
        var filter = new DriveLibraryFilter([first, next, otherArtist, otherAccount, untagged]);

        Assert.Equal(3, filter.Albums.Count);
        Assert.Equal(3, filter.Albums.Select(album => album.Label).Distinct().Count());
        var compilation = Assert.Single(filter.Albums, album => filter.Apply("", album: album.Id).Count == 2);
        Assert.StartsWith("Thành Phố · Hai Mùa", compilation.Label);
        Assert.Equal(new[] { first, next }, filter.Apply("hai mua", album: compilation.Id));
        Assert.Equal(next, Assert.Single(filter.Apply("khach moi", new HashSet<DriveTrackId> { Morning.Id }, compilation.Id)));
        Assert.Contains(untagged, filter.Apply(""));
    }

    [Fact]
    public void AlbumPlaybackOrderUsesDiscAndTrackWithFileNameOrderForUnnumberedTracks()
    {
        var discTwo = new DriveLibraryEntry(Track("account-a", "disc-two", "01.flac"), new("Một", "Ca sĩ", "Album", DiscNumber: 2, TrackNumber: 1));
        var trackTen = new DriveLibraryEntry(Track("account-a", "ten", "10.flac"), new("Mười", "Ca sĩ", "Album", TrackNumber: 10));
        var trackTwo = new DriveLibraryEntry(Track("account-a", "two", "20.flac"), new("Hai", "Ca sĩ", "Album", DiscNumber: 1, TrackNumber: 2));
        var unnumberedFirst = new DriveLibraryEntry(Track("account-a", "extra-a", "A.flac"), new(null, "Ca sĩ", "Album"));
        var unnumberedSecond = new DriveLibraryEntry(Track("account-a", "extra-b", "B.flac"), new(null, "Ca sĩ", "Album"));
        DriveLibraryEntry[] input = [discTwo, trackTen, trackTwo, unnumberedFirst, unnumberedSecond];
        var filter = new DriveLibraryFilter(input);
        var album = Assert.Single(filter.Albums);
        var visible = filter.Apply("", album: album.Id);

        Assert.Equal(input, filter.Apply(""));
        Assert.Equal(new[] { trackTwo, trackTen, discTwo, unnumberedFirst, unnumberedSecond }, visible);
        Assert.Equal(visible.Select(row => row.Track), album.Tracks);
        var queue = new DrivePlaybackQueue(visible.Select(row => row.Track), trackTwo.Track);
        var completed = new PlaybackSnapshot(TimeSpan.FromSeconds(8), false, null) { ReachedEnd = true };
        Assert.Equal(trackTen.Track, queue.TakeNext(completed));
        Assert.Equal(discTwo.Track, queue.TakeNext(completed));
    }

    private static DriveTrack Track(string account, string id, string name) => new(account, id, name, 100, "initial", null);

    private static DriveLibraryFilter MakeFilter(params DriveTrack[] tracks) =>
        new(tracks.Select(track => new DriveLibraryEntry(track)).ToArray());
}
