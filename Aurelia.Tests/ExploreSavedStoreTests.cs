using Aurelia.App;
using Xunit;

namespace Aurelia.Tests;

public sealed class ExploreSavedStoreTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("aurelia-explore-");

    [Fact]
    public void SavedSamplesSurviveReopeningInOrderAndAreRemovedIndividually()
    {
        string path = Path.Combine(_folder.FullName, "library.db");
        var store = new ExploreSavedStore(path);
        Assert.Empty(store.ReadAll());

        store.SetSaved("qua-khung-cua", true);
        store.SetSaved("san-nha-giua-trua", true);
        store.SetSaved("qua-khung-cua", true);

        var reopened = new ExploreSavedStore(path);
        Assert.Equal(["qua-khung-cua", "san-nha-giua-trua"], reopened.ReadAll());
        reopened.SetSaved("qua-khung-cua", false);
        Assert.Equal(["san-nha-giua-trua"], store.ReadAll());
    }

    [Fact]
    public void FavoriteTracksSurviveReopeningAndStaySeparateFromExploreBookmarks()
    {
        string path = Path.Combine(_folder.FullName, "library.db");
        var store = new ExploreSavedStore(path);
        store.SetSaved("sample", true);
        store.SetFavorite("sample:sample", true);
        store.SetFavorite("local:C:/nhac/hay.flac", true);
        store.SetFavorite("sample:sample", false);

        var reopened = new ExploreSavedStore(path);
        Assert.Equal(["sample"], reopened.ReadAll());
        Assert.Equal(["local:C:/nhac/hay.flac"], reopened.ReadFavorites());
    }

    public void Dispose() => _folder.Delete(recursive: true);
}
