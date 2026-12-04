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
        if (SelectedDriveAlbum is not { Id: { } album, Label: var label })
        {
            return;
        }

        var tracks = _driveLibrary.Apply("", album: album).Select(row => row.Track).ToArray();
        if (tracks.Length == 0)
        {
            return;
        }

        await RunDriveAsync($"Đang chuẩn bị lưu album {label}…", async (status, cancellationToken) =>
        {
            DrivePlayback.OfflineAlbumResult result;
            bool completed = false;
            try
            {
                var playback = new DrivePlayback(_drive, _library, _cache);
                var progress = CreateDriveProgress(cancellationToken);
                result = await Task.Run(() => playback.KeepAlbumOfflineAsync(tracks,
                    (number, track) => status.Report($"Đang giữ bài {number}/{tracks.Length} · {track.Name}…"),
                    progress, cancellationToken), cancellationToken);
                completed = true;
            }
            finally
            {
                if (!_closing)
                {
                    try
                    {
                        await RefreshLibraryAsync();
                    }
                    catch (Exception exception) when (!completed)
                    {
                        // Keep the original download or cancellation error if the refresh also fails.
                        Debug.WriteLine(exception);
                    }
                }
            }

            string message = $"Đã giữ ngoại tuyến {result.Saved}/{tracks.Length} bài trong album {label}.";
            if (result.Unavailable > 0)
            {
                message += $" Có {result.Unavailable} bài không còn truy cập được. Bài đầu tiên cần kiểm tra là {result.FirstUnavailable}.";
            }
            ShowDriveStatus(result.Unavailable == 0 ? InfoBarSeverity.Success : InfoBarSeverity.Warning, message);
        }, savingAlbum: true);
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
