using System.Diagnostics;
using Aurelia.App.Drive;
using Aurelia.Audio;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;

namespace Aurelia.App;

public sealed partial class MainWindow
{
    private static readonly string DataDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Aurelia");
    private readonly DriveClient _drive = new(Path.Combine(DataDirectory, "google-oauth-desktop.json"),
        new DriveConnectionStore(Path.Combine(DataDirectory, "drive-connection.bin")));
    private readonly DriveLibrary _library = new(Path.Combine(DataDirectory, "library.db"));
    private readonly DriveCache _cache = new(Path.Combine(DataDirectory, "drive-cache"));
    private CancellationTokenSource? _driveCancellation;
    private bool _libraryLoading = true;
    private bool _driveConnected;
    private bool _driveAllowsPlaybackControls;
    private bool _refreshingFoldersOnStartup;
    private DriveTrack? _loadingDriveTrack;
    private DrivePlaybackQueue? _driveQueue;
    private DriveCache.CachedTrack? _playingCacheFile;
    private string? _playingDriveName;
    private DriveTrack? SelectedDriveTrack => (DriveTracks.SelectedItem as DriveLibraryEntry)?.Track;

    private async Task InitializeDriveAsync()
    {
        IReadOnlyList<DriveFolder> startupFolders = [];
        try
        {
            _driveConnected = await Task.Run(() => File.Exists(Path.Combine(DataDirectory, "drive-connection.bin")));
            await RefreshLibraryAsync();
            if (_driveConnected && !_closing)
            {
                startupFolders = await Task.Run(() => _drive.GetConnectedAccountId() is { } accountId
                    ? _library.ListFolders(accountId, startupRefreshOnly: true) : []);
            }
        }
        catch (Exception exception)
        {
            if (!_closing)
            {
                ShowDriveStatus(InfoBarSeverity.Error, exception is DriveException ? exception.Message :
                    $"Không mở được thư viện Drive. (0x{exception.HResult:X8})");
            }
        }
        finally
        {
            _libraryLoading = false;
            if (!_closing)
            {
                UpdateDriveControls();
                UpdatePlaylistControls();
                if (PlaylistSection.Visibility == Visibility.Visible && BrowsingGenres)
                {
                    _ = ReadCachedGenresAsync();
                }
            }
        }
        if (startupFolders.Count > 0)
        {
            await RunDriveAsync("Đang tự cập nhật thư mục Google Drive…", (status, cancellationToken) =>
                RefreshDriveFoldersAsync(startupFolders[0].AccountId, startupFolders, status, cancellationToken),
                refreshingFoldersOnStartup: true);
        }
    }

    private sealed record DriveTargetFolder(string Path, string Label);

    private async Task<string?> PickDriveDownloadFolderAsync()
    {
        var choices = new List<DriveTargetFolder>();
        if (!string.IsNullOrWhiteSpace(_localFolderPath) && Directory.Exists(_localFolderPath))
        {
            try
            {
                foreach (string sub in Directory.EnumerateDirectories(_localFolderPath)
                    .OrderBy(d => Path.GetFileName(d), StringComparer.CurrentCultureIgnoreCase))
                {
                    string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(sub));
                    if (!string.IsNullOrWhiteSpace(name) && !name.StartsWith('.'))
                    {
                        choices.Add(new(sub, name));
                    }
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Debug.WriteLine(error);
            }

            string rootName = Path.GetFileName(Path.TrimEndingDirectorySeparator(_localFolderPath));
            choices.Add(new(_localFolderPath, $"Thư mục gốc ({(string.IsNullOrWhiteSpace(rootName) ? _localFolderPath : rootName)})"));
        }

        if (choices.Count == 0)
        {
            return (await new FolderPicker(AppWindow.Id).PickSingleFolderAsync())?.Path;
        }

        string? activeSubfolder = (LibraryFilterBox?.SelectedItem as LocalSubfolderOption)?.SubfolderKey;
        var defaultChoice = !string.IsNullOrEmpty(activeSubfolder)
            ? choices.FirstOrDefault(c => string.Equals(c.Label, activeSubfolder, StringComparison.OrdinalIgnoreCase)) ?? choices[0]
            : choices[0];

        var combo = new ComboBox
        {
            ItemsSource = choices,
            DisplayMemberPath = nameof(DriveTargetFolder.Label),
            SelectedItem = defaultChoice,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var pathPreview = new TextBlock
        {
            Text = defaultChoice.Path,
            FontSize = 12,
            Foreground = GetThemeBrush("AureliaMutedBrush"),
            TextWrapping = TextWrapping.Wrap
        };
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is DriveTargetFolder selected) pathPreview.Text = selected.Path;
        };

        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(new TextBlock
        {
            Text = "Chọn thư mục con (hoặc thư mục khác trên máy) để lưu bài hát tải về từ Google Drive:",
            TextWrapping = TextWrapping.Wrap
        });
        panel.Children.Add(combo);
        panel.Children.Add(pathPreview);

        var dialog = new ContentDialog
        {
            XamlRoot = Shell.XamlRoot,
            Title = "Chọn thư mục lưu nhạc",
            Content = panel,
            PrimaryButtonText = "Tải vào đây",
            SecondaryButtonText = "Chọn thư mục khác…",
            CloseButtonText = "Hủy",
            DefaultButton = ContentDialogButton.Primary
        };

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary)
        {
            return (combo.SelectedItem as DriveTargetFolder)?.Path;
        }
        if (result == ContentDialogResult.Secondary)
        {
            return (await new FolderPicker(AppWindow.Id).PickSingleFolderAsync())?.Path;
        }
        return null;
    }

    private async void DriveClicked(object sender, RoutedEventArgs args)
    {
        string? folder = await PickDriveDownloadFolderAsync();
        if (string.IsNullOrWhiteSpace(folder) || _closing)
        {
            return;
        }

        string folderLabel = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
        if (string.IsNullOrWhiteSpace(folderLabel)) folderLabel = folder;

        int downloaded = 0;
        int skippedExisting = 0;
        int failed = 0;
        await RunDriveAsync($"Chọn file FLAC hoặc thư mục Google Drive để tải vào «{folderLabel}»…", async (status, cancellationToken) =>
        {
            var result = await _drive.ImportAsync(status, cancellationToken);
            if (result is null)
            {
                ShowDriveStatus(InfoBarSeverity.Informational, "Bạn đã hủy chọn từ Google Drive.");
                return;
            }

            _driveConnected = await Task.Run(() => _drive.GetConnectedAccountId() is not null, cancellationToken);
            if (result.Tracks.Count == 0)
            {
                ShowDriveStatus(InfoBarSeverity.Warning, "Không tìm thấy file FLAC có thể tải trong các mục đã chọn.");
                return;
            }

            Directory.CreateDirectory(folder);
            var playback = new DrivePlayback(_drive, _library, _cache);
            for (int i = 0; i < result.Tracks.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var track = result.Tracks[i];
                string targetCandidate = Path.Combine(folder, Path.GetFileName(track.Name));
                if (File.Exists(targetCandidate) && track.Size > 0 && new FileInfo(targetCandidate).Length == track.Size)
                {
                    skippedExisting++;
                    continue;
                }

                status.Report($"Đang tải ({i + 1}/{result.Tracks.Count}): {track.Name}…");
                var progress = CreateDriveProgress(cancellationToken);
                try
                {
                    await Task.Run(() => playback.DownloadToFolderAsync(track, folder, progress, cancellationToken), cancellationToken);
                    downloaded++;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception error) when (error is DriveException or IOException or UnauthorizedAccessException)
                {
                    failed++;
                }
            }

            string summary = $"Đã tải {downloaded} bài từ Google Drive vào «{folderLabel}».";
            if (skippedExisting > 0) summary += $" Bỏ qua {skippedExisting} bài đã có sẵn.";
            if (failed > 0) summary += $" {failed} bài không tải được.";
            ShowDriveStatus(failed > 0 ? InfoBarSeverity.Warning : InfoBarSeverity.Success, summary);
        }, allowPlaybackControls: true);

        if (!_closing && (downloaded > 0 || skippedExisting > 0))
        {
            await ReloadLocalFolderAfterDownloadAsync(folder);
        }
    }

    private async void PlayDriveClicked(object sender, RoutedEventArgs args) => await PlaySelectedDriveAsync();

    private async void DownloadDriveClicked(object sender, RoutedEventArgs args)
    {
        if (!DownloadDriveButton.IsEnabled || SelectedDriveTrack is not { } track) return;
        string? folder = _localFolderPath ?? await LoadLocalFolderAsync(choose: true);
        if (folder is null || _closing || !DownloadDriveButton.IsEnabled) return;

        string? saved = null;
        await RunDriveAsync($"Đang tải {track.Name} về thư mục trên máy…", async (_, cancellationToken) =>
        {
            var playback = new DrivePlayback(_drive, _library, _cache);
            var progress = CreateDriveProgress(cancellationToken);
            saved = await Task.Run(() => playback.DownloadToFolderAsync(track, folder, progress, cancellationToken), cancellationToken);
            ShowDriveStatus(InfoBarSeverity.Success, $"Đã lưu {Path.GetFileName(saved)} vào thư mục trên máy.");
        }, allowPlaybackControls: true);

        if (saved is null || _closing) return;
        var download = new LocalFolderTrack(saved, Path.GetFileName(saved));
        var tracks = LocalMusicFolder.Sort(_localFolderTracks.Where(item =>
            !string.Equals(item.Path, saved, StringComparison.OrdinalIgnoreCase)).Append(download));
        SetLocalFolder(folder, tracks);
        LibraryTabs.SelectedItem = LibrarySongs;
        ShowSection(LibrarySection);
        await PlayLocalFolderTrackAsync(new LocalFolderQueue(_localFolderName, tracks, Array.IndexOf(tracks, download)));
    }

    private async Task PlaySelectedDriveAsync(bool allowQueue = true)
    {
        if (!PlayDriveButton.IsEnabled || SelectedDriveTrack is not { } selected)
        {
            return;
        }

        var queue = new DrivePlaybackQueue(DriveTracks.Items.OfType<DriveLibraryEntry>().Select(row => row.Track), selected)
        {
            AutoAdvance = allowQueue && DriveQueueCheck.IsChecked == true
        };
        await PlayWithDriveQueueAsync(selected, queue);
    }

    private async Task PlayWithDriveQueueAsync(DriveTrack selected, DrivePlaybackQueue queue)
    {
        _driveQueue = null;
        if (await PlayDriveTrackAsync(selected))
        {
            queue.SetShuffle(_shufflePlayback);
            _driveQueue = queue;
        }
        if (!_closing) RefreshPlayerQueue();
    }

    private void DriveQueuePreferenceChanged(object sender, RoutedEventArgs args)
    {
        if (_driveQueue is { PlaylistName: null } queue) queue.AutoAdvance = DriveQueueCheck.IsChecked == true;
    }

    private async Task MoveDriveQueueAsync(bool previous, PlaybackSnapshot? completion)
    {
        bool automatic = completion is not null;
        string? output = automatic ? _player.OutputDeviceId : null;
        if (_libraryLoading || _driveQueue is not { } queue || (automatic && (!queue.AutoAdvance || output is null)) ||
            queue.Peek(previous) is not { } next)
        {
            return;
        }

        if (_driveLibrary.Find(next.Id) is not { } row)
        {
            _driveQueue = null;
            RefreshPlayerQueue();
            return;
        }

        if (DriveTracks.Items.Contains(row))
        {
            DriveTracks.SelectedItem = row;
        }
        if (await PlayDriveTrackAsync(row.Track, output))
        {
            if (completion is { } snapshot) queue.TakeNext(snapshot);
            else queue.Move(previous);
        }
        else if (automatic)
        {
            _driveQueue = null;
        }
        if (!_closing) RefreshPlayerQueue();
    }

    private async Task<bool> PlayDriveTrackAsync(DriveTrack selected, string? automaticOutput = null)
    {
        bool opened = false;
        string initialStatus = automaticOutput is null ? "Đang kiểm tra file trên Google Drive…" :
            $"Đang chuẩn bị bài kế tiếp · {selected.Name}…";
        await RunDriveAsync(initialStatus, async (status, cancellationToken) =>
        {
            _loadingDriveTrack = selected;
            UpdateDriveControls();
            var progress = CreateDriveProgress(cancellationToken);

            string lyricsKey = LyricsTrack.DriveKey(selected.AccountId, selected.FileId);
            LyricsPrefetch? prefetch = null;
            DriveCache.CachedTrack? cached = null;
            try
            {
                var playback = new DrivePlayback(_drive, _library, _cache);
                var (track, file, offline, tags) = await Task.Run(() => playback.PrepareAsync(selected, current =>
                {
                    status.Report($"Đang chuẩn bị {current.Name}…");
                    prefetch = StartLyricsPrefetch(current, lyricsKey, cancellationToken);
                }, progress, cancellationToken), cancellationToken);
                cached = file;
                cancellationToken.ThrowIfCancellationRequested();
                _loadingDriveTrack = null;
                UpdateDriveControls();
                if (track != selected || _driveLibrary.Find(track.Id) is not { Format: not null, GenresIndexed: true } known || tags != known.Tags)
                {
                    await RefreshLibraryAsync(track);
                }
                else if (!offline)
                {
                    await RefreshDrivePinForTrackAsync(track);
                }

                await _outputSuspension;
                cancellationToken.ThrowIfCancellationRequested();
                await RunCommandAsync(() => Task.Run(() =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string path = cached.Path;
                    bool outputSuspended = _player.IsOutputSuspended;
                    _player.Open(path);
                    _localQueue = null;
                    _playingCacheFile?.Dispose();
                    _playingCacheFile = cached;
                    cached = null;
                    _playingExploreSample = null;
                    _playingDriveName = tags?.Title ?? track.Name;
                    _openedLyricsTrack = LyricsTrack.ForDriveFile(lyricsKey, path, track.Name, track.Revision, prefetch, offline);
                    prefetch = null;
                    cancellationToken.ThrowIfCancellationRequested();
                    StartOpenedPlayback(automaticOutput, outputSuspended);
                    opened = true;
                }, cancellationToken), propagateError: true);
                if (!opened)
                {
                    ShowDriveStatus(InfoBarSeverity.Informational, "Chưa mở được bài. Bấm Phát bài đã chọn để thử lại.");
                    return;
                }
                RememberLibraryTrack(track.Id);

                if (offline)
                {
                    ShowDriveStatus(InfoBarSeverity.Informational, $"Đang phát ngoại tuyến bản đã tải của {track.Name}.");
                }
                else if (!_closing)
                {
                    DriveNotice.IsOpen = false;
                }
            }
            finally
            {
                cached?.Dispose();
                prefetch?.Dispose();
            }
        }, playingTrack: true);
        return opened;
    }

    private async void ManageDriveCacheClicked(object sender, RoutedEventArgs args)
    {
        await RunDriveAsync("Đang tính dung lượng bộ nhớ đệm…", async (_, cancellationToken) =>
        {
            var usage = await Task.Run(_cache.Measure, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (_closing || Content.XamlRoot is not { } root)
            {
                return;
            }

            var dialog = new ContentDialog
            {
                XamlRoot = root,
                RequestedTheme = Shell.RequestedTheme,
                Title = "Bộ nhớ đệm Google Drive",
                Content = new TextBlock
                {
                    Text = $"Đang dùng {FormatCacheBytes(usage.Bytes)} trên {FormatCacheBytes(usage.Limit)}. " +
                        $"Đã giữ ngoại tuyến {FormatCacheBytes(usage.PinnedBytes)}. " +
                        "Dọn bộ nhớ đệm giữ lại các bài được giữ ngoại tuyến và bài đang mở.",
                    TextWrapping = TextWrapping.Wrap
                },
                PrimaryButtonText = "Dọn bộ nhớ đệm",
                IsPrimaryButtonEnabled = usage.Bytes > usage.PinnedBytes,
                CloseButtonText = "Đóng",
                DefaultButton = ContentDialogButton.Close
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            {
                if (!_closing)
                {
                    DriveNotice.IsOpen = false;
                }
                return;
            }

            cancellationToken.ThrowIfCancellationRequested();
            var remaining = await Task.Run(_cache.Clear, cancellationToken);
            ShowDriveStatus(InfoBarSeverity.Success, $"Đã dọn bộ nhớ đệm. Còn dùng {FormatCacheBytes(remaining.Bytes)}.");
        });
    }

    private static string FormatCacheBytes(long bytes) => bytes switch
    {
        >= 1024L * 1024 * 1024 => $"{bytes / (1024d * 1024 * 1024):0.##} GiB",
        >= 1024 * 1024 => $"{bytes / (1024d * 1024):0.##} MiB",
        >= 1024 => $"{bytes / 1024d:0.##} KiB",
        _ => $"{bytes} B"
    };

    private async void ReconnectDriveClicked(object sender, RoutedEventArgs args)
    {
        await RunDriveAsync("Chọn tài khoản Google Drive trong trình duyệt…", async (_, cancellationToken) =>
        {
            bool connected = await _drive.ReconnectAsync(cancellationToken);
            if (!_closing)
            {
                if (connected)
                {
                    _driveQueue = null;
                }
                _driveConnected |= connected;
                ShowDriveStatus(connected ? InfoBarSeverity.Success : InfoBarSeverity.Informational,
                    connected ? "Đã kết nối Google Drive. Bạn có thể phát bài trong thư viện." : "Bạn đã hủy kết nối.");
            }
        });
    }

    private async void DisconnectDriveClicked(object sender, RoutedEventArgs args)
    {
        await RunDriveAsync("Đang ngắt kết nối Google Drive…", async (_, cancellationToken) =>
        {
            await Task.Run(_drive.Disconnect, cancellationToken);
            _driveQueue = null;
            _driveConnected = false;
            if (!_closing)
            {
                ShowDriveStatus(InfoBarSeverity.Informational, "Đã ngắt kết nối trên máy này. Danh sách bài vẫn nằm trong thư viện.");
            }
        });
    }

    private async Task RunDriveAsync(string initialStatus, Func<IProgress<string>, CancellationToken, Task> command,
        bool savingOfflineGroup = false, bool allowPlaybackControls = false, bool refreshingFoldersOnStartup = false,
        bool playingTrack = false)
    {
        if (_closing || _libraryLoading || _driveCancellation is not null || (_busy && !refreshingFoldersOnStartup))
        {
            return;
        }

        using var cancellation = new CancellationTokenSource();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
        if (!savingOfflineGroup)
        {
            timeout.CancelAfter(refreshingFoldersOnStartup ? TimeSpan.FromSeconds(30) : TimeSpan.FromMinutes(10));
        }
        _driveCancellation = cancellation;
        _driveNoticeForPlayback = playingTrack;
        UpdateNowDriveStatus();
        _refreshingFoldersOnStartup = refreshingFoldersOnStartup;
        _driveAllowsPlaybackControls = savingOfflineGroup || allowPlaybackControls || refreshingFoldersOnStartup;
        CancelDriveButton.IsEnabled = true;
        if (!refreshingFoldersOnStartup)
        {
            _seekTimer.Stop();
        }
        UpdateEnabled();
        ShowDriveStatus(InfoBarSeverity.Informational, initialStatus);

        var progress = new Progress<string>(message =>
        {
            if (!_closing && _driveCancellation == cancellation && !timeout.IsCancellationRequested)
            {
                ShowDriveStatus(InfoBarSeverity.Informational, message);
            }
        });

        try
        {
            await command(progress, timeout.Token);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            if (!_closing)
            {
                ShowDriveStatus(cancellation.IsCancellationRequested ? InfoBarSeverity.Informational : InfoBarSeverity.Warning,
                    cancellation.IsCancellationRequested ? "Đã hủy thao tác Google Drive." : "Đã hết thời gian chờ Google Drive. Hãy thử lại.");
            }
        }
        catch (Exception exception)
        {
            if (!_closing)
            {
                if (exception is DriveException { NeedsReconnect: true })
                {
                    _driveConnected = File.Exists(Path.Combine(DataDirectory, "drive-connection.bin"));
                }

                string message = exception switch
                {
                    DriveException => exception.Message,
                    InvalidDataException or EndOfStreamException => "File tải về thiếu dữ liệu hoặc sai định dạng FLAC.",
                    System.Text.Json.JsonException => "Không đọc được thông tin Google. Hãy kiểm tra cấu hình OAuth rồi thử lại.",
                    HttpRequestException httpError => $"Không kết nối được với Google Drive ({httpError.HttpRequestError}). Hãy kiểm tra mạng/VPN rồi thử lại.",
                    OperationCanceledException => "Kết nối Google Drive bị quá thời gian chờ. Hãy kiểm tra mạng rồi thử lại.",
                    { HResult: unchecked((int)0x8889000A) } =>
                        "Đầu ra âm thanh đang được ứng dụng khác sử dụng. Hãy giải phóng thiết bị rồi phát lại.",
                    IOException => "Không đọc hoặc ghi được file trên máy. Hãy kiểm tra dung lượng ổ đĩa rồi thử lại.",
                    UnauthorizedAccessException => "Không có quyền ghi vào thư mục trên máy. Hãy chọn thư mục khác.",
                    _ => $"Không thể hoàn tất thao tác Google Drive. (0x{exception.HResult:X8})"
                };
                ShowDriveStatus(InfoBarSeverity.Error, message);
            }
        }
        finally
        {
            _loadingDriveTrack = null;
            _driveCancellation = null;
            _driveAllowsPlaybackControls = false;
            _refreshingFoldersOnStartup = false;
            if (!_closing)
            {
                DriveProgress.Visibility = Visibility.Collapsed;
                DriveProgress.Value = 0;
                UpdateEnabled();
            }
        }
    }

    private void UpdateDriveControls()
    {
        if (DisconnectDriveButton is null || DownloadDriveButton is null || ChooseLocalFolderButton is null)
        {
            return;
        }

        bool ready = !_closing && !_libraryLoading && !_busy && _driveCancellation is null;
        DriveButton.IsEnabled = ready;
        RefreshDriveFoldersButton.IsEnabled = ready && _driveConnected;
        PlayDriveButton.IsEnabled = ready && SelectedDriveTrack is not null;
        DownloadDriveButton.IsEnabled = ready && _localFolderScan is null && SelectedDriveTrack is not null;
        ChooseLocalFolderButton.IsEnabled = !_closing && _localFolderScan is null && _driveCancellation is null;
        DriveOfflineButton.Content = _selectedTrackPinned == true ? "Bỏ giữ ngoại tuyến" : "Giữ ngoại tuyến";
        DriveOfflineButton.IsEnabled = ready && _selectedTrackPinned.HasValue;
        DriveSearchBox.IsEnabled = !_closing && !_libraryLoading && _driveLibrary.Count > 0;
        DriveFolderFilterBox.Visibility = _driveLibrary.Folders.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        DriveFolderFilterBox.IsEnabled = !_closing && !_libraryLoading && _driveLibrary.Folders.Count > 0;
        bool folderHasWarning = SelectedDriveFolder?.HasAccessWarning == true;
        ShowDriveFolderWarningButton.Visibility = folderHasWarning ? Visibility.Visible : Visibility.Collapsed;
        ShowDriveFolderWarningButton.IsEnabled = ready && folderHasWarning;
        UpdateDriveFolderOfflineControls(ready);
        DriveAlbumFilterBox.IsEnabled = DriveSearchBox.IsEnabled && _driveLibrary.Albums.Count > 0;
        UpdateDriveAlbumOfflineControls(ready);
        DriveSearchBox.IsEnabled = _localFolderTracks.Length > 0 || _driveLibrary.Count > 0;
        DriveQueueCheck.IsEnabled = ready && (DriveTracks.Items.Count > 0 || DriveQueueCheck.IsChecked == true);
        ReconnectDriveButton.IsEnabled = ready;
        DisconnectDriveButton.IsEnabled = ready && _driveConnected;
        ManageDriveCacheButton.IsEnabled = ready;
        CancelDriveButton.Visibility = _driveCancellation is not null && (!_busy || _refreshingFoldersOnStartup)
            ? Visibility.Visible : Visibility.Collapsed;
        LibraryCards.IsItemClickEnabled = ready;
        if (ArtistCards is not null) ArtistCards.IsItemClickEnabled = ready;
    }

    private async void DriveSelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_applyingDriveFilter)
        {
            return;
        }

        if (_loadingDriveTrack is { } loading && SelectedDriveTrack?.Id != loading.Id)
        {
            _driveCancellation?.Cancel();
        }

        await RefreshOfflinePinAsync();
    }

    private IProgress<double> CreateDriveProgress(CancellationToken cancellationToken) => new Progress<double>(percent =>
    {
        if (!_closing && !cancellationToken.IsCancellationRequested && _driveCancellation is not null)
        {
            DriveProgress.Visibility = Visibility.Visible;
            DriveProgress.Value = percent;
        }
    });

    private void CancelDriveClicked(object sender, RoutedEventArgs args) => _driveCancellation?.Cancel();

    private void ShowDriveStatus(InfoBarSeverity severity, string message, Button? actionButton = null)
    {
        if (!_closing)
        {
            DriveNotice.Severity = severity;
            DriveNotice.Message = message;
            DriveNotice.ActionButton = actionButton;
            DriveNotice.IsOpen = true;
        }
    }

    private void ReleaseDriveFile()
    {
        _playingCacheFile?.Dispose();
        _playingCacheFile = null;
        _playingDriveName = null;
        _driveQueue = null;
    }

    private void DisposePlayer()
    {
        try
        {
            _player.Dispose();
        }
        finally
        {
            ReleaseDriveFile();
        }
    }
}
