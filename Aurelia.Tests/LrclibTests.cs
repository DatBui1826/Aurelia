using Aurelia.Audio;
using Xunit;

namespace Aurelia.Tests;

public sealed class LrclibTests
{
    [Fact]
    public void RecognizesAFileNameWithATrackNumberAndMultipleArtists()
    {
        var query = LyricsQuery.FromFileName("402 - Bài mẫu - Ca sĩ, Khách mời.flac");

        Assert.Equal(new LyricsQuery("Bài mẫu", "Ca sĩ, Khách mời"), query);
        Assert.Null(LyricsQuery.FromFileName("Bai mau.flac"));
    }

    [Fact]
    public void PrefersSyncedLyricsAndRejectsDifferentVersions()
    {
        var query = new LyricsQuery("Bài mẫu", "Ca sĩ, Khách mời", "Album A");
        var plain = new LyricsCandidate("Bài mẫu", "Ca sĩ feat. Khách mời", "Album A", 121, false, "Lời thường", null);
        var synced = plain with { SyncedLyrics = "[00:02]Lời đồng bộ" };
        var alternate = synced with { Title = "Bài mẫu (Live)" };
        var differentAlbum = synced with { Album = "Album B" };
        var incorrectDuration = synced with { DurationSeconds = 125 };

        Assert.Equal(synced, LrclibClient.Match(query, TimeSpan.FromSeconds(121),
            [plain, alternate, differentAlbum, incorrectDuration, synced]));
    }

    [Fact]
    public void RefusesConflictingLyricsForEquallyPlausibleRecordings()
    {
        var query = new LyricsQuery("Bài mẫu", "Ca sĩ");
        var first = new LyricsCandidate("Bài mẫu", "Ca sĩ", "Album A", 121, false, "Mẫu A", null);
        var second = first with { Album = "Album B", PlainLyrics = "Mẫu B" };

        Assert.Null(LrclibClient.Match(query, TimeSpan.FromSeconds(121), [first, second]));
        Assert.Equal(first, LrclibClient.Match(query, TimeSpan.FromSeconds(121), [first]));
    }

    [Fact]
    public void UsesPlainLyricsWhenAnAlternativeHasOnlyUnreadableTimestamps()
    {
        var query = new LyricsQuery("Bài mẫu", "Ca sĩ");
        var plain = new LyricsCandidate("Bài mẫu", "Ca sĩ", null, 121, false, "Lời thường", null);
        var malformed = plain with { PlainLyrics = null, SyncedLyrics = "[00:99]Mốc lỗi" };

        Assert.Equal(plain, LrclibClient.Match(query, TimeSpan.FromSeconds(121), [malformed, plain]));
    }

    [Fact]
    public void FlexibleMatchFindsSyncedLyricsForRemixTitlesAndSlightDurationDifferences()
    {
        var query = new LyricsQuery("Ghệ Đẹp - Remix", "Cain, LCKing, TiLo");
        var synced = new LyricsCandidate("Ghệ Đẹp", "LCKing", "Single", 214, false, "Lời thường", "[00:10.00]Ghệ đẹp nhất cả khu");

        Assert.Equal("Ghệ Đẹp", LrclibClient.StripTitleDecorators("Ghệ Đẹp - Remix"));
        Assert.Equal("Romantic Homicide", LrclibClient.StripTitleDecorators("Romantic Homicide (feat. Guest) [Remastered]"));
        Assert.Equal(synced, LrclibClient.MatchFlexible(query, TimeSpan.FromSeconds(210), [synced]));
    }
}
