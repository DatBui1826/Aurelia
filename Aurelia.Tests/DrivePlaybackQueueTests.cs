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

    [Fact]
    public void NamedPlaylistUsesCompleteTrackIdentityAndPreservesItsSavedOrder()
    {
        var before = Track("account-b", "shared");
        var selected = Track("account-a", "shared");
        var next = Track("account-b", "next");
        var last = Track("account-a", "last");
        var queue = new DrivePlaybackQueue([before, selected, next, last], selected, "Cuối tuần");
        Assert.Equal("Cuối tuần", queue.PlaylistName);
        Assert.Equal([next, last], queue.GetUpcoming());
        Assert.Equal(next, queue.TakeNext(Completed));
        Assert.Equal(last, queue.TakeNext(Completed));
        Assert.Null(queue.TakeNext(Completed));
    }

    [Fact]
    public void PreviousAndNextFollowTheActualShuffleHistoryWithoutRepeatingUnplayedTracks()
    {
        var a = Track("account-a", "a");
        var b = Track("account-a", "b");
        var c = Track("account-a", "c");
        var d = Track("account-a", "d");
        var queue = new DrivePlaybackQueue([a, b, c, d], d);

        Assert.Equal(c, queue.Peek(previous: true));
        queue.SetShuffle(true);
        var shuffled = queue.GetUpcoming();
        Assert.True(shuffled.ToHashSet().SetEquals([a, b, c]));
        Assert.Equal(3, shuffled.Length);
        Assert.Null(queue.Peek(previous: true));
        queue.Move(previous: false);
        Assert.Equal(shuffled[0], queue.Current);
        Assert.Equal(d, queue.Peek(previous: true));
        queue.Move(previous: true);
        Assert.Equal(d, queue.Current);
        Assert.Equal(shuffled, queue.GetUpcoming());
        queue.Move(previous: false);
        Assert.Equal(shuffled[1..], queue.GetUpcoming());
    }

    [Fact]
    public void TurningOffDriveAutoplayStillAllowsManualNavigation()
    {
        var first = Track("account-a", "first");
        var next = Track("account-a", "next");
        var queue = new DrivePlaybackQueue([first, next], first) { AutoAdvance = false };

        Assert.Null(queue.TakeNext(Completed));
        Assert.Equal(next, queue.Peek(previous: false));
        queue.Move(previous: false);
        Assert.Equal(first, queue.Peek(previous: true));
        queue.Move(previous: true);
        Assert.Equal(next, Assert.Single(queue.GetUpcoming()));
    }

    private static DriveTrack Track(string account, string id) => new(account, id, id + ".flac", 100, "revision", null);
}
