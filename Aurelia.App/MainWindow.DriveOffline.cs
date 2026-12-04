using System.Diagnostics;
using Aurelia.App.Drive;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Aurelia.App;

public sealed partial class MainWindow
{
    private bool? _selectedTrackPinned;
    private int _pinReadVersion;

    private DriveAlbum? SelectedDriveAlbum => DriveAlbumFilterBox?.SelectedItem as DriveAlbum;

    private async void DriveAlbumOfflineClicked(object sender, RoutedEventArgs args)
    {
        if (SelectedDriveAlbum is not { Id: not null } album)
        {
            return;
        }

        await RunDriveAlbumOfflineAsync($"Đang chuẩn bị lưu album {album.Label}…", async (status, cancellationToken) =>
        {
            var playback = new DrivePlayback(_drive, _library, _cache);
            var progress = CreateDriveProgress(cancellationToken);
            var result = await Task.Run(() => playback.KeepAlbumOfflineAsync(album.Tracks,
                (number, track) => status.Report($"Đang giữ bài {number}/{album.Tracks.Count} · {track.Name}…"),
                progress, cancellationToken), cancellationToken);

            string message = $"Đã giữ ngoại tuyến {result.Saved}/{album.Tracks.Count} bài trong album {album.Label}.";
            if (result.Unavailable > 0)
            {
                message += $" Có {result.Unavailable} bài không còn truy cập được. Bài đầu tiên cần kiểm tra là {result.FirstUnavailable}.";
            }
            return (result.Unavailable == 0 ? InfoBarSeverity.Success : InfoBarSeverity.Warning, message);
        }, savingAlbum: true);
    }

    private async void DriveAlbumUnpinClicked(object sender, RoutedEventArgs args)
    {
        if (SelectedDriveAlbum is not { Id: not null } album)
        {
            return;
        }

        await RunDriveAlbumOfflineAsync($"Đang bỏ giữ album {album.Label}…", async (_, cancellationToken) =>
        {
            await Task.Run(() => _cache.Unpin(album.Tracks, cancellationToken), cancellationToken);
            return (InfoBarSeverity.Success, $"Đã bỏ giữ album {album.Label}. Các bản tải có thể được dọn trong Bộ nhớ đệm.");
        });
    }

    private Task RunDriveAlbumOfflineAsync(string initialStatus,
        Func<IProgress<string>, CancellationToken, Task<(InfoBarSeverity Severity, string Message)>> change,
        bool savingAlbum = false) =>
        RunDriveAsync(initialStatus, async (status, cancellationToken) =>
        {
            (InfoBarSeverity Severity, string Message) result;
            bool completed = false;
            try
            {
                result = await change(status, cancellationToken);
                completed = true;
            }
            finally
            {
                if (!_closing)
                {
                    try
                    {
                        await (savingAlbum ? RefreshLibraryAsync() : RefreshDrivePinSnapshotAsync());
                    }
                    catch (Exception exception) when (!completed)
                    {
                        // Keep the original download or cancellation error if the refresh also fails.
                        Debug.WriteLine(exception);
                    }
                }
            }

            ShowDriveStatus(result.Severity, result.Message);
        }, savingAlbum);

    private void UpdateDriveAlbumOfflineControls(bool ready)
    {
        var album = SelectedDriveAlbum;
        bool selected = album?.Id is not null;
        DriveAlbumOfflineButton.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
        DriveAlbumOfflineButton.IsEnabled = ready && selected;
        DriveAlbumOfflineSummary.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;

        int? saved = selected && _pinnedDriveTracks is { } pins
            ? album!.Tracks.Count(track => pins.Contains(track.Id)) : null;
        DriveAlbumOfflineCount.Text = saved is { } count
            ? $"Đã giữ ngoại tuyến {count}/{album!.Tracks.Count} bài" : "Chưa đọc được trạng thái ngoại tuyến của album.";
        DriveAlbumUnpinButton.Visibility = saved is > 0 ? Visibility.Visible : Visibility.Collapsed;
        DriveAlbumUnpinButton.IsEnabled = ready && saved is > 0;
    }

    private async void DriveOfflineClicked(object sender, RoutedEventArgs args)
    {
        if (SelectedDriveTrack is not { } selected || _selectedTrackPinned is not { } isPinned)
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
                    await RefreshLibraryAsync();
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
                await RefreshLibraryAsync();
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
        if (SelectedDriveTrack is not { } selected)
        {
            return;
        }

        bool? pinned = await Task.Run(() => ReadOfflinePin(selected));
        if (!_closing && version == _pinReadVersion)
        {
            _selectedTrackPinned = pinned;
            UpdateDriveControls();
        }
    }

    private bool? ReadOfflinePin(DriveTrack track)
    {
        try
        {
            return _cache.GetPinnedTrack(track) is not null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
