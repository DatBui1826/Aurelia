using Aurelia.App.Drive;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Aurelia.App;

public sealed partial class MainWindow
{
    private CancellationTokenSource? _genreIndexCancellation;

    private string GenrePlaylistMessage()
    {
        if (_genreIndexCancellation is not null) return "Đang đọc thể loại từ các bản FLAC có sẵn trên máy…";
        int pending = _driveLibrary.Tracks.Count(row => !row.GenresIndexed);
        return pending > 0
            ? $"Còn {pending} bài chưa đọc tag. Aurelia bổ sung thể loại khi có bản FLAC để đọc."
            : "Playlist tự nhóm theo tag thể loại trong thư viện Drive.";
    }

    private async Task ReadCachedGenresAsync()
    {
        if (_closing || _libraryLoading || _genreIndexCancellation is not null) return;
        var pending = _driveLibrary.Tracks.Where(row => !row.GenresIndexed).Select(row => row.Track).ToArray();
        if (pending.Length == 0) return;

        using var cancellation = new CancellationTokenSource();
        _genreIndexCancellation = cancellation;
        PlaylistGenreNote.Text = GenrePlaylistMessage();
        try
        {
            bool read = await Task.Run(() => IndexCachedGenres(pending, cancellation.Token), cancellation.Token);
            if (read && !_closing)
            {
                await RefreshLibraryAsync();
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception error) when (error is Microsoft.Data.Sqlite.SqliteException or IOException or UnauthorizedAccessException)
        {
            if (!_closing && BrowsingGenres)
            {
                ReportPlaylist("Chưa cập nhật được nhóm thể loại. Mở lại mục Theo thể loại để thử lại.", InfoBarSeverity.Warning);
            }
        }
        finally
        {
            _genreIndexCancellation = null;
            if (!_closing) PlaylistGenreNote.Text = GenrePlaylistMessage();
        }
    }

    private bool IndexCachedGenres(IEnumerable<DriveTrack> pending, CancellationToken cancellationToken)
    {
        bool read = false;
        foreach (var track in pending)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var file = _cache.TryOpenMetadata(track);
                if (file is null) continue;
                _library.IndexAudioTags(track, file.Name, cancellationToken);
                read = true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // An unavailable cached copy can be indexed the next time the file plays.
            }
        }
        return read;
    }

    private async void CopyGenrePlaylistClicked(object sender, RoutedEventArgs args)
    {
        if (OpenGenrePlaylist is { } genre)
        {
            string name = DrivePlaylistStore.FitName(genre.Name);
            await SavePlaylistAsync(() => _playlistStore.Create(name, genre.Tracks, copy: true));
        }
    }
}
