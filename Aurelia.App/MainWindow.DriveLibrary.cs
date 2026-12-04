using Aurelia.App.Drive;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace Aurelia.App;

public sealed partial class MainWindow
{
    private DriveLibraryFilter _driveLibrary = new([]);
    private IReadOnlySet<DriveTrackId>? _pinnedDriveTracks;
    private int _pinSnapshotVersion;
    private bool _applyingDriveFilter;

    private void DriveTracksPointerWheelChanged(object sender, PointerRoutedEventArgs args)
    {
        var wheel = args.GetCurrentPoint(DriveTracks).Properties;
        if (wheel.IsHorizontalMouseWheel || wheel.MouseWheelDelta == 0)
        {
            return;
        }

        var listScroll = FindDriveListScroll(DriveTracks);
        bool scrollUp = wheel.MouseWheelDelta > 0;
        if (listScroll is not null && (scrollUp
            ? listScroll.VerticalOffset >= 1
            : listScroll.ScrollableHeight - listScroll.VerticalOffset >= 1))
        {
            return;
        }

        // WinUI consumes wheel input over the list even after it reaches an edge.
        double offset = MainScroll.VerticalOffset - wheel.MouseWheelDelta / 2.0;
        MainScroll.ChangeView(null, Math.Clamp(offset, 0, MainScroll.ScrollableHeight), null, disableAnimation: true);
        args.Handled = true;
    }

    private static ScrollViewer? FindDriveListScroll(DependencyObject element)
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(element); index++)
        {
            var child = VisualTreeHelper.GetChild(element, index);
            if ((child as ScrollViewer ?? FindDriveListScroll(child)) is { } scroll)
            {
                return scroll;
            }
        }
        return null;
    }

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

        ApplyDriveLibraryFilter(selectFirst: true);
        if (SelectedDriveAlbum?.Id is not null)
        {
            await RefreshDrivePinSnapshotAsync();
        }
    }

    private async void DrivePinnedFilterChanged(object sender, RoutedEventArgs args)
    {
        ApplyDriveLibraryFilter();
        if (DrivePinnedOnlyCheck?.IsChecked == true)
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
        if (pinned is null && DrivePinnedOnlyCheck.IsChecked == true)
        {
            DrivePinnedOnlyCheck.IsChecked = false;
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
        if (DrivePinnedOnlyCheck.IsChecked == true)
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
            DriveFolderFilterBox is null || DrivePinnedOnlyCheck is null || DriveTracks is null)
        {
            return;
        }

        DriveTrackId? previousId = selectFirst ? null : SelectedDriveTrack?.Id;
        bool onlyPinned = DrivePinnedOnlyCheck.IsChecked == true;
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
            var visible = _driveLibrary.Apply(query, onlyPinned ? _pinnedDriveTracks : null, album, folder);
            DriveTracks.ItemsSource = visible;
            DriveTracks.Visibility = visible.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            EmptyLibrary.Visibility = visible.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
            EmptyLibrary.Text = folder is not null && !onlyPinned && album is null && string.IsNullOrWhiteSpace(query)
                ? "Chưa có bài trong danh sách đã đọc của thư mục này." : _driveLibrary.Count == 0 ? "Chưa có bài từ Google Drive." :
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
        _ = RefreshOfflinePinAsync();
    }
}
