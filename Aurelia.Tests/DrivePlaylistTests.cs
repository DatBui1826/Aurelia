using Aurelia.App;
using Aurelia.App.Drive;
using Xunit;

namespace Aurelia.Tests;

public sealed class DrivePlaylistTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("Aurelia.PlaylistTests.");

    [Fact]
    public void SavesTrackReferencesInOrderAndRejectsAnOverwriteFromAStaleWindow()
    {
        string path = Path.Combine(_directory.FullName, "library.db");
        var store = new DrivePlaylistStore(path);
        var first = new DriveTrackId("account-a", "shared");
        var second = new DriveTrackId("account-b", "shared");
        var original = Assert.IsType<DrivePlaylist>(store.Create("  Cuối tuần  ", [first, second, first]));
        Assert.Null(store.Create("CUỐI TUẦN", []));
        Assert.Equal([first, second], original.Tracks);

        var reopened = new DrivePlaylistStore(path);
        Assert.Equal("Cuối tuần", Assert.Single(reopened.ReadAll()).Name);
        Assert.Equal([first, second], Assert.Single(reopened.ReadAll()).Tracks);
        Assert.NotNull(reopened.Update(original, "Nghe tối", [second, first]));
        Assert.Null(store.Update(original, "Mất thay đổi", [first]));
        var updated = Assert.Single(store.ReadAll());
        Assert.Equal("Nghe tối", updated.Name);
        Assert.Equal([second, first], updated.Tracks);
    }

    [Fact]
    public void CopiesGenresIndependentlyAndGroupsCaseVariantsAndUnknownTracks()
    {
        var jazzAndIndie = Entry("a", "Ánh nắng", "JAZZ\u001fIndie");
        var jazz = Entry("b", "Buổi trưa", "Jazz");
        var unknown = Entry("c", "Cuối phố", null);
        var groups = DriveGenrePlaylist.FromLibrary([unknown, jazz, jazzAndIndie]);
        var jazzGroup = Assert.Single(groups, group => group.Key.Equals("Jazz", StringComparison.OrdinalIgnoreCase));
        Assert.Equal([jazzAndIndie.Track.Id, jazz.Track.Id], jazzGroup.Tracks);
        Assert.Equal([jazzAndIndie.Track.Id], Assert.Single(groups, group => group.Key == "Indie").Tracks);
        Assert.Equal([unknown.Track.Id], Assert.Single(groups, group => group.Key == "").Tracks);
        Assert.Equal("Chưa rõ thể loại", groups[^1].Name);

        var store = new DrivePlaylistStore(Path.Combine(_directory.FullName, "library.db"));
        Assert.NotNull(store.Create("Jazz", []));
        var copy = Assert.IsType<DrivePlaylist>(store.Create("Jazz", jazzGroup.Tracks, copy: true));
        Assert.Equal("Jazz (2)", copy.Name);
        Assert.NotNull(store.Update(copy, copy.Name, [jazz.Track.Id]));
        Assert.Equal([jazzAndIndie.Track.Id, jazz.Track.Id], jazzGroup.Tracks);
    }

    private static DriveLibraryEntry Entry(string id, string name, string? genres) =>
        new(new DriveTrack("account", id, name + ".flac", 100, "rev", null), new AudioFileTags(name, null, null, GenreTags: genres));

    public void Dispose() => _directory.Delete(recursive: true);
}
