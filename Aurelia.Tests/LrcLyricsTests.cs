using Aurelia.Audio;
using Xunit;

namespace Aurelia.Tests;

public sealed class LrcLyricsTests
{
    [Fact]
    public void ParseSortsRepeatedTimestampsAndPreservesVietnamese()
    {
        var lyrics = LrcLyrics.Parse("\uFEFF[ar:Tác giả]\r\n[00:03.405][0:01.2]Một dòng lời\r\n" +
            "[00:02.03]Dòng thứ hai\n[00:61]Sai giây\n[00:03.405]Hát cùng nhau\n[00:04]\n[offset:+250]");

        Assert.Equal(250, lyrics.OffsetMilliseconds);
        Assert.Collection(lyrics.Lines,
            line => Assert.Equal(new LrcLine(TimeSpan.FromMilliseconds(1200), "Một dòng lời"), line),
            line => Assert.Equal(new LrcLine(TimeSpan.FromMilliseconds(2030), "Dòng thứ hai"), line),
            line => Assert.Equal(new LrcLine(TimeSpan.FromMilliseconds(3405), "Một dòng lời\nHát cùng nhau"), line),
            line => Assert.Equal(new LrcLine(TimeSpan.FromSeconds(4), ""), line));
    }

    [Theory]
    [InlineData(749, -1)]
    [InlineData(750, 0)]
    [InlineData(1749, 0)]
    [InlineData(1750, 1)]
    [InlineData(2750, -1)]
    public void FindsLineAtActualPlaybackPositionIncludingOffset(int position, int expected)
    {
        var lyrics = LrcLyrics.Parse("[offset:+150]\n[00:01]First\n[00:02]Second\n[00:03]");
        Assert.Equal(expected, lyrics.FindActiveLine(TimeSpan.FromMilliseconds(position), 100));
    }

    [Fact]
    public void SeekUsesTheSameOffsetsAsHighlightAndClampsToTrackStart()
    {
        var lyrics = LrcLyrics.Parse("[00:00.2]First\n[00:05]Second\n[offset:+100]");
        Assert.Equal(TimeSpan.Zero, lyrics.GetSeekPosition(lyrics.Lines[0], 500));
        Assert.Equal(TimeSpan.FromMilliseconds(5100), lyrics.GetSeekPosition(lyrics.Lines[1], -200));
        Assert.Equal(1, lyrics.FindActiveLine(lyrics.GetSeekPosition(lyrics.Lines[1], -200), -200));
    }

    [Fact]
    public void IgnoresInvalidTimestampsAndOffsets()
    {
        var lyrics = LrcLyrics.Parse("[offset:abc]\n[abc:12]Text\n[00:12.0000]Text\n[99999999999:05]Text");
        Assert.Equal(0, lyrics.OffsetMilliseconds);
        Assert.Empty(lyrics.Lines);
    }
}
