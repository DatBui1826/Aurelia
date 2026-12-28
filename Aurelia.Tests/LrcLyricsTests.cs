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
    [InlineData("[02:03.100]v1: <02:03.157>Tới <02:03.417>đê, <02:03.931>tới <02:04.258>đê<02:04.524>", 123100, "Tới đê, tới đê")]
    [InlineData("v2: <02:04.852>Bae, <02:05.152>back <02:05.272>up<02:06.208>", 124852, "Bae, back up")]
    [InlineData("<02:13.156>We <02:13.296>nor<02:13.5>", 133156, "We nor")]
    [InlineData("[00:01]v1: I <3 you", 1000, "v1: I <3 you")]
    public void ParseShowsOnlyLyricsAndUsesTheAvailableLineTime(string text, int milliseconds, string expected)
    {
        var lyrics = LrcLyrics.Parse(text);
        var line = Assert.Single(lyrics.Lines);
        var time = TimeSpan.FromMilliseconds(milliseconds);

        Assert.Equal(expected, line.Text);
        Assert.Equal(time, lyrics.GetSeekPosition(line));
        Assert.Equal(0, lyrics.FindActiveLine(time));
    }

    [Fact]
    public void KaraokeUsesWordBoundariesAndTheSameOffsetAsLineSeeking()
    {
        var lyrics = LrcLyrics.Parse("[offset:+100]\n[00:02.000]v1: <00:02.100>Tới <00:02.400>đê!<00:02.650>\n[00:03]Dòng thường");
        var line = lyrics.Lines[0];
        Assert.Equal("Tới đê!", line.Text);
        Assert.True(lyrics.HasWordTiming);
        Assert.Collection(line.Words,
            word => Assert.Equal(new LrcWord(0, 4, TimeSpan.FromMilliseconds(2100), TimeSpan.FromMilliseconds(2400)), word),
            word => Assert.Equal(new LrcWord(4, 3, TimeSpan.FromMilliseconds(2400), TimeSpan.FromMilliseconds(2650)), word));
        var before = lyrics.GetTimingPosition(TimeSpan.FromMilliseconds(1949), 50);
        var first = lyrics.GetTimingPosition(TimeSpan.FromMilliseconds(1950), 50);
        var second = lyrics.GetTimingPosition(TimeSpan.FromMilliseconds(2250), 50);
        Assert.Equal(LrcWordState.Upcoming, line.Words[0].StateAt(before));
        Assert.Equal(LrcWordState.Current, line.Words[0].StateAt(first));
        Assert.Equal(LrcWordState.Sung, line.Words[0].StateAt(second));
        Assert.Equal(LrcWordState.Current, line.Words[1].StateAt(second));
        Assert.Equal(LrcWordState.Sung, line.Words[1].StateAt(lyrics.GetTimingPosition(TimeSpan.FromMilliseconds(2500), 50)));
        Assert.Equal(LrcWordState.Current, line.Words[0].StateAt(first));
        Assert.Empty(lyrics.Lines[1].Words);
    }

    [Fact]
    public void KaraokeShiftsRepeatedLinesAndKeepsTimingsForSimultaneousVoices()
    {
        var lyrics = LrcLyrics.Parse("[00:01][00:03]<00:01.1>First <00:01.4>voice\n[00:01]v2: <00:01.2>Second<00:01.6>");
        Assert.Equal("First voice\nSecond", lyrics.Lines[0].Text);
        Assert.Equal(TimeSpan.FromMilliseconds(1200), lyrics.Lines[0].Words[2].Start);
        Assert.Equal("Second", lyrics.Lines[0].Text.Substring(lyrics.Lines[0].Words[2].Index, lyrics.Lines[0].Words[2].Length));
        Assert.Equal(TimeSpan.FromMilliseconds(3100), lyrics.Lines[1].Words[0].Start);
        Assert.Equal(TimeSpan.FromMilliseconds(3400), lyrics.Lines[1].Words[1].Start);
    }

    [Theory]
    [InlineData("[00:01]<00:02>First <00:01.5>voice", "First voice")]
    [InlineData("[00:01]First <00:01.5>voice", "First voice")]
    [InlineData("[00:01]First voice", "First voice")]
    public void LyricsWithNoUsableWordTimingRetainLineSync(string text, string expected)
    {
        var lyrics = LrcLyrics.Parse(text);
        Assert.False(lyrics.HasWordTiming);
        Assert.Equal(expected, Assert.Single(lyrics.Lines).Text);
        Assert.Equal(0, lyrics.FindActiveLine(TimeSpan.FromSeconds(1)));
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

    [Fact]
    public void UniversalWordTimingCoversLineSyncedAndCjkLyrics()
    {
        var raw = LrcLyrics.Parse("[00:05.00]Ánh đèn vàng rơi\n[00:25.00]君の名前を呼ぶ\n[00:30.00]Cuối bài");
        Assert.False(raw.HasWordTiming);

        var universal = raw.WithUniversalWordTiming(TimeSpan.FromSeconds(36));
        Assert.True(universal.HasWordTiming);

        // Short 4-word Vietnamese line before a 20s instrumental gap finishes naturally instead of stretching 18s.
        var vnWords = universal.Lines[0].Words;
        Assert.Equal(4, vnWords.Count);
        Assert.True((vnWords[^1].End!.Value - vnWords[0].Start).TotalSeconds < 5.0);

        // Japanese CJK line without spaces is tokenized into syllable-level spans.
        var jpWords = universal.Lines[1].Words;
        Assert.True(jpWords.Count >= 6);
    }

    [Fact]
    public void PlainLyricsSynthesizeWordSyncedKaraokeAcrossTrackDuration()
    {
        string plain = "Dòng một mở đầu\nDòng hai tiếp nối\n\nĐiệp khúc vang lên rất dài để thử trọng số";
        var lyrics = LrcLyrics.FromPlainText(plain, TimeSpan.FromSeconds(180));

        Assert.NotNull(lyrics);
        Assert.True(lyrics!.HasWordTiming);
        Assert.Equal(3, lyrics.Lines.Count);
        Assert.True(lyrics.Lines[0].Time > TimeSpan.FromSeconds(2));
        Assert.True(lyrics.Lines[2].Time > lyrics.Lines[1].Time);
        Assert.All(lyrics.Lines, line => Assert.NotEmpty(line.Words));
    }
}
