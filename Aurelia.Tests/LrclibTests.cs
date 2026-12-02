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
}
