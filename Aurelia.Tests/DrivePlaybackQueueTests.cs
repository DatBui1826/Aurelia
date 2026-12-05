using Aurelia.App.Drive;
using Aurelia.Audio;
using Xunit;

namespace Aurelia.Tests;

public sealed class DrivePlaybackQueueTests
{
    private static readonly PlaybackSnapshot Completed = new(TimeSpan.FromSeconds(8), false, null) { ReachedEnd = true };

    [Fact]
    public void ContinuesAfterTheSelectedFileInLibraryOrderWithinItsAccount()
    {
        var first = Track("account-a", "first");
        var selected = Track("account-a", "selected");
        var otherAccount = Track("account-b", "selected");
        var next = Track("account-a", "next");
        var last = Track("account-a", "last");
        var queue = new DrivePlaybackQueue([first, selected, otherAccount, next, last], selected with { Revision = "updated" });

        var upcoming = queue.GetUpcoming();
        Assert.Equal(new[] { next, last }, upcoming);
        Assert.Equal(next, queue.TakeNext(Completed));
        Assert.Equal(last, Assert.Single(queue.GetUpcoming()));
        Assert.Equal(2, upcoming.Length);
        Assert.Equal(last, queue.TakeNext(Completed));
        Assert.Null(queue.TakeNext(Completed));
        Assert.Equal(0, queue.RemainingCount);
    }

    [Fact]
    public void WaitsForCleanCompletionWithoutConsumingAnItemOnPauseSeekOrError()
    {
        var selected = Track("account-a", "selected");
        var next = Track("account-a", "next");
        var queue = new DrivePlaybackQueue([selected, next], selected);

        Assert.Null(queue.TakeNext(new PlaybackSnapshot(TimeSpan.FromSeconds(8), false, null)));
        Assert.Null(queue.TakeNext(new PlaybackSnapshot(TimeSpan.FromSeconds(2), true, null)));
        Assert.Null(queue.TakeNext(new PlaybackSnapshot(TimeSpan.FromSeconds(4), false, new IOException())));
        Assert.Equal(next, queue.TakeNext(Completed));
    }

    [Fact]
    public void StopsWhenTheSelectedFileIsMissingOrLastInItsAccount()
    {
        var selected = Track("account-a", "selected");
        var otherAccount = Track("account-b", "selected");

        Assert.Null(new DrivePlaybackQueue([otherAccount], selected).TakeNext(Completed));
        Assert.Null(new DrivePlaybackQueue([selected, otherAccount], selected).TakeNext(Completed));
    }

    private static DriveTrack Track(string account, string id) => new(account, id, id + ".flac", 100, "revision", null);
}
