using Aurelia.App;
using Xunit;

namespace Aurelia.Tests;

public sealed class LyricsStoreTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("Aurelia.Tests.");

    private string DatabasePath => Path.Combine(_directory.FullName, "library.db");

    [Fact]
    public void PlainLyricsPersistForOnlyTheMatchingTrackAndRevision()
    {
        var plain = new OnlineLyrics(null, "Lời thường", false);
        var store = new LyricsStore(DatabasePath);
        Assert.True(store.SaveOnline("track-a", "revision-1", plain));

        var reopened = new LyricsStore(DatabasePath);
        Assert.Equal(plain, reopened.ReadOnline("track-a", "revision-1"));
        Assert.Null(reopened.ReadOnline("track-a", "revision-2"));
        Assert.Null(reopened.ReadOnline("track-b", "revision-1"));
    }

    [Fact]
    public void OnlineResultsArrivingAfterManualLyricsDoNotReplaceThemOrTheirOffset()
    {
        const string manual = "[00:01.00]Lời chọn thủ công";
        var store = new LyricsStore(DatabasePath);
        store.SaveOffset("track-a", 100);
        store.SaveText("track-a", manual);

        var delayed = new LyricsStore(DatabasePath);
        Assert.False(delayed.SaveOnline("track-a", "revision-1", new OnlineLyrics("[00:01.00]Lời tự động", null, false)));
        Assert.Equal((manual, 100), delayed.Read("track-a"));
        Assert.Null(delayed.ReadOnline("track-a", "revision-1"));
    }

    public void Dispose() => _directory.Delete(recursive: true);
}
