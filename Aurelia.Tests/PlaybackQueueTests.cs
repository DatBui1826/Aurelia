using Aurelia.App;
using Xunit;

namespace Aurelia.Tests;

public sealed class PlaybackQueueTests
{
    [Fact]
    public void SupportsInsertNextAppendRemoveAndJump()
    {
        var queue = new PlaybackQueue<string>(["A", "B", "C"], 0);
        queue.InsertNext("X");
        queue.Append("Y");
        Assert.Equal(["X", "B", "C", "Y"], queue.GetUpcoming());

        Assert.True(queue.RemoveUpcomingAt(1)); // removes B
        Assert.Equal(["X", "C", "Y"], queue.GetUpcoming());

        Assert.Equal("C", queue.JumpToUpcoming(1));
        Assert.Equal("C", queue.Current);
        Assert.Equal(["Y"], queue.GetUpcoming());
    }
}
