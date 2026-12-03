using Aurelia.App.Drive;
using Xunit;

namespace Aurelia.Tests;

public sealed class DriveLibraryFilterTests
{
    private static readonly DriveTrack Night = Track("account-a", "night", "02 - Đêm Thành Phố.flac");
    private static readonly DriveTrack Morning = Track("account-a", "morning", "03 - Bình Minh.flac");
    private static readonly DriveTrack OtherAccount = Track("account-b", "night", "01 - Đêm Thành Phố.flac");

    [Theory]
    [InlineData("dem thanh pho")]
    [InlineData("  PHỐ\tđÊm  ")]
    [InlineData("Đe\u0302m Thành")]
    public void MatchesVietnameseAcrossCaseAccentsAndTokenOrder(string query)
    {
        var filter = new DriveLibraryFilter([OtherAccount, Night, Morning]);

        Assert.Equal(new[] { OtherAccount, Night }, filter.Apply(query));
    }

    [Fact]
    public void MatchesEveryTermAndReturnsNoRowsWhenAMatchIsMissing()
    {
        var filter = new DriveLibraryFilter([Night, Morning]);

        Assert.Empty(filter.Apply("dem binh"));
        Assert.Equal(new[] { Night, Morning }, filter.Apply("  "));
    }

    [Fact]
    public void APartialUtf16InputDuringEditingDoesNotBreakSearch()
    {
        var filter = new DriveLibraryFilter([Night]);

        Assert.Empty(filter.Apply("\uD800"));
    }

    [Fact]
    public void CombinesSearchWithPinsAndUsesTheAccountAndFileIdAcrossRevisions()
    {
        var renamed = Night with { Revision = "new", Name = "02 - Đêm Mưa.flac" };
        var filter = new DriveLibraryFilter([OtherAccount, renamed, Morning]);
        var pinned = new HashSet<DriveTrackId> { Night.Id, Morning.Id };

        Assert.Equal(renamed, Assert.Single(filter.Apply("dem", pinned)));
        Assert.Equal(renamed, filter.Find(Night.Id));
        Assert.Equal(new[] { renamed, Morning }, filter.Apply("", pinned));
        Assert.Empty(filter.Apply("", new HashSet<DriveTrackId>()));
    }

    private static DriveTrack Track(string account, string id, string name) => new(account, id, name, 100, "initial", null);
}
