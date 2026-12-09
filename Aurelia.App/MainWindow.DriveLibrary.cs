using Aurelia.App.Drive;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Aurelia.App;

public sealed partial class MainWindow
{
    private DriveLibraryFilter _driveLibrary = new([]);
    private IReadOnlySet<DriveTrackId>? _pinnedDriveTracks;
    private int _pinSnapshotVersion;
    private bool _applyingDriveFilter;

    private async Task RefreshLibraryAsync(DriveTrack? select = null)
    {
        int version = ++_pinSnapshotVersion;
        var (library, pinned) = await Task.Run(() =>
        {
            var (tracks, folders) = _library.ReadContents();
            return (new DriveLibraryFilter(tracks, folders), ReadPinnedDriveTracks());
        });
        if (_closing)
        {
            return;
        }

        _driveLibrary = library;
        if (version == _pinSnapshotVersion)
        {
            SetPinnedDriveTracks(pinned);
        }
        ApplyDriveLibraryFilter(select?.Id, refreshChoices: true);
        RefreshPlaylistLibrary();
    }

    private IReadOnlySet<DriveTrackId>? ReadPinnedDriveTracks()
    {
        try
        {
            return _cache.ListPinnedTrackIds();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void DriveSearchChanged(object sender, TextChangedEventArgs args) => ApplyDriveLibraryFilter();

    private async void DriveFolderChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_applyingDriveFilter)
        {
            return;
        }

        ApplyDriveLibraryFilter(selectFirst: true);
        if (SelectedDriveFolder?.Id is not null)
        {
            await RefreshDrivePinSnapshotAsync();
        }
    }

    private async void DriveAlbumChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_applyingDriveFilter)
        {
            return;
        }

        if (_albumPage is not null && _albumPage.Album != SelectedDriveAlbum?.Id)
        {
            _albumPage = null;
        }
        ApplyDriveLibraryFilter(selectFirst: true);
        if (SelectedDriveAlbum?.Id is not null)
        {
            await RefreshDrivePinSnapshotAsync();
        }
    }

    private async void LibraryFilterChanged(object sender, SelectionChangedEventArgs args)
    {
        ApplyDriveLibraryFilter();
        if (LibraryOfflineOption is not null && ReferenceEquals(LibraryFilterBox?.SelectedItem, LibraryOfflineOption))
        {
            await RefreshDrivePinSnapshotAsync();
        }
    }

    private async Task RefreshDrivePinSnapshotAsync()
    {
        if (_closing)
        {
            return;
        }

        int version = ++_pinSnapshotVersion;
        var pinned = await Task.Run(ReadPinnedDriveTracks);
        if (!_closing && version == _pinSnapshotVersion)
        {
            SetPinnedDriveTracks(pinned);
            ApplyDriveLibraryFilter();
        }
    }

    private void SetPinnedDriveTracks(IReadOnlySet<DriveTrackId>? pinned)
    {
        _pinnedDriveTracks = pinned;
        if (pinned is null && ReferenceEquals(LibraryFilterBox.SelectedItem, LibraryOfflineOption))
        {
            LibraryFilterBox.SelectedIndex = 0;
        }
    }

    private async Task RefreshDrivePinForTrackAsync(DriveTrack track)
    {
        if (_pinnedDriveTracks is null)
        {
            return;
        }

        int version = ++_pinSnapshotVersion;
        bool? pinned = await Task.Run(() => ReadOfflinePin(track));
        if (_closing || version != _pinSnapshotVersion || pinned is not { } held ||
            _pinnedDriveTracks is not { } current || current.Contains(track.Id) == held)
        {
            return;
        }

        var updated = new HashSet<DriveTrackId>(current);
        if (held)
        {
            updated.Add(track.Id);
        }
        else
        {
            updated.Remove(track.Id);
        }
        _pinnedDriveTracks = updated;
        if (ReferenceEquals(LibraryFilterBox.SelectedItem, LibraryOfflineOption))
        {
            ApplyDriveLibraryFilter();
        }
        else
        {
            UpdateDriveControls();
        }
    }

    private void ApplyDriveLibraryFilter(DriveTrackId? selectedId = null, bool refreshChoices = false, bool selectFirst = false)
    {
        if (_closing || _applyingDriveFilter || DriveSearchBox is null || DriveAlbumFilterBox is null ||
            DriveFolderFilterBox is null || LibraryFilterBox is null || DriveTracks is null || LibraryCards is null || LocalFolderPanel is null)
        {
            return;
        }

        var recentState = CaptureRecentShelf();
        DriveTrackId? previousId = selectFirst ? null : SelectedDriveTrack?.Id;
        bool onlyPinned = ReferenceEquals(LibraryFilterBox.SelectedItem, LibraryOfflineOption);
        string query = DriveSearchBox.Text;

        _applyingDriveFilter = true;
        try
        {
            DriveAlbumId? album = SelectedDriveAlbum?.Id;
            DriveFolderId? folder = SelectedDriveFolder?.Id;
            if (refreshChoices)
            {
                DriveFolderOption[] folders = [new(null, "Tất cả thư mục", []), .. _driveLibrary.Folders];
                var selectedFolder = folders.FirstOrDefault(option => option.Id == folder) ?? folders[0];
                DriveFolderFilterBox.ItemsSource = folders;
                DriveFolderFilterBox.SelectedItem = selectedFolder;
                folder = selectedFolder.Id;
                DriveAlbum[] albums = [new(null, "Tất cả album", []), .. _driveLibrary.Albums];
                var selectedAlbum = albums.FirstOrDefault(option => option.Id == album) ?? albums[0];
                DriveAlbumFilterBox.ItemsSource = albums;
                DriveAlbumFilterBox.SelectedItem = selectedAlbum;
                album = selectedAlbum.Id;
            }
            if (_albumPage?.Album is not null && album is null)
            {
                _albumPage = null;
            }
            var scopedRows = _driveLibrary.Apply(query, onlyPinned ? _pinnedDriveTracks : null, album, folder,
                hiResOnly: LibraryFilterBox.SelectedIndex == 1);
            if (_artistPage is { Artist: { } artist })
            {
                scopedRows = scopedRows.Where(row => DriveLibraryFilter.ArtistKey(row) == artist).ToArray();
            }
            if (_albumPage is { Album: null })
            {
                scopedRows = scopedRows.Where(row => DriveLibraryFilter.AlbumId(row) is null).ToArray();
            }
            var visible = OrderLibraryRows(scopedRows, album is not null);
            if (DriveTracks.ItemsSource is not IReadOnlyList<DriveLibraryEntry> current || !current.SequenceEqual(visible))
            {
                DriveTracks.ItemsSource = visible;
            }
            RenderLibrary(visible);
            EmptyLibrary.Text = _driveLibrary.Count == 0 ? "Chưa có bài từ Google Drive." :
                LibraryFilterBox.SelectedIndex == 1 && string.IsNullOrWhiteSpace(query) && album is null && folder is null
                ? "Chưa có bài Hi-Res phù hợp. Aurelia đọc thông số FLAC khi có bản tải." :
                folder is not null && !onlyPinned && album is null && string.IsNullOrWhiteSpace(query)
                && LibraryFilterBox.SelectedIndex == 0 && _artistPage is null && _albumPage is null
                ? "Chưa có bài trong danh sách đã đọc của thư mục này." :
                onlyPinned && string.IsNullOrWhiteSpace(query) && album is null && folder is null ? "Chưa có bài đã giữ ngoại tuyến." :
                "Không tìm thấy bài phù hợp.";
            DriveTracks.SelectedItem = visible.FirstOrDefault(row => row.Track.Id == selectedId) ??
                visible.FirstOrDefault(row => row.Track.Id == previousId) ??
                (selectFirst || _loadingDriveTrack is null ? visible.FirstOrDefault() : null);
        }
        finally
        {
            _applyingDriveFilter = false;
        }
        RestoreRecentShelf(recentState);
        _ = RefreshOfflinePinAsync();
    }
}
