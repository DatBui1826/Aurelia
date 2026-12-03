using Aurelia.App.Drive;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Aurelia.App;

public sealed partial class MainWindow
{
    private bool? _selectedTrackPinned;
    private int _pinReadVersion;

    private async void DriveOfflineClicked(object sender, RoutedEventArgs args)
    {
        if (DriveTracks.SelectedItem is not DriveTrack selected || _selectedTrackPinned is not { } isPinned)
        {
            return;
        }

        string initialStatus = isPinned ? "Đang bỏ giữ ngoại tuyến…" : "Đang chuẩn bị bản ngoại tuyến…";
        await RunDriveAsync(initialStatus, async (status, cancellationToken) =>
        {
            try
            {
                if (isPinned)
                {
                    await Task.Run(() => _cache.Unpin(selected), cancellationToken);
                    ShowDriveStatus(InfoBarSeverity.Success, $"Đã bỏ giữ ngoại tuyến {selected.Name}.");
                    return;
                }

                _loadingDriveTrack = selected;
                UpdateDriveControls();
                var progress = CreateDriveProgress(cancellationToken);
                var playback = new DrivePlayback(_drive, _library, _cache);
                var prepared = await Task.Run(() => playback.PrepareAsync(selected,
                    current => status.Report($"Đang tải bản ngoại tuyến của {current.Name}…"),
                    progress, cancellationToken, keepOffline: true), cancellationToken);
                prepared.File.Dispose();

                _loadingDriveTrack = null;
                UpdateDriveControls();
                if (!prepared.Offline && prepared.Track != selected)
                {
                    await RefreshLibraryAsync(Equals(DriveTracks.SelectedItem, selected) ? prepared.Track : null);
                }
                ShowDriveStatus(InfoBarSeverity.Success, $"Đã giữ ngoại tuyến {prepared.Track.Name}.");
            }
            finally
            {
                await RefreshOfflinePinAsync();
            }
        });
    }

    private async Task RefreshOfflinePinAsync()
    {
        if (_closing || DriveOfflineButton is null)
        {
            return;
        }

        int version = ++_pinReadVersion;
        _selectedTrackPinned = null;
        UpdateDriveControls();
        if (DriveTracks.SelectedItem is not DriveTrack selected)
        {
            return;
        }

        bool pinned;
        try
        {
            pinned = await Task.Run(() => _cache.GetPinnedTrack(selected) is not null);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return;
        }

        if (!_closing && version == _pinReadVersion)
        {
            _selectedTrackPinned = pinned;
            UpdateDriveControls();
        }
    }
}
