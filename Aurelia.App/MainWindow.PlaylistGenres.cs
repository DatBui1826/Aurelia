using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Aurelia.App;

public sealed partial class MainWindow
{
    private readonly CancellationTokenSource? _genreIndexCancellation = null;

    private Task ReadCachedGenresAsync()
    {
        _localGenrePlaylists = LocalPlaylistStore.GroupByGenre(_localFolderTracks);
        return Task.CompletedTask;
    }

    private async void CopyGenrePlaylistClicked(object sender, RoutedEventArgs args)
    {
        if (OpenGenrePlaylist is not { } genre) return;
        string name = LocalPlaylistStore.FitName(genre.Name);
        var paths = genre.Tracks.Select(t => t.Path).ToArray();
        await SaveLocalPlaylistAsync(() => _localPlaylistStore.Create(name, paths, copy: true), created =>
        {
            ReportPlaylist($"Đã lưu thể loại \"{genre.Name}\" thành playlist \"{created.Name}\".", InfoBarSeverity.Success);
        }, "Không lưu được playlist thể loại.");
    }
}
