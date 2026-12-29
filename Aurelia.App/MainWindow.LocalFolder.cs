using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;

namespace Aurelia.App;

public sealed partial class MainWindow
{
    private readonly LocalLibraryCache _localLibraryCache = new(Path.Combine(DataDirectory, "library.db"));
    private CancellationTokenSource? _localFolderScan;
    private LocalFolderTrack[] _localFolderTracks = [];
    private string[] _localFolders = [];
    private string? _localFolderPath;
    private string _localFolderName = "";
    private LocalFolderQueue? _localQueue;
    private readonly List<FileSystemWatcher> _folderWatchers = [];
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _folderWatchTimer;
    private static string LocalFolderChoiceFile => Path.Combine(DataDirectory, "music-folder.txt");

    private sealed class LocalFolderQueue(string name, LocalFolderTrack[] tracks, int index) : PlaybackQueue<LocalFolderTrack>(tracks, index)
    {
        public string Name { get; } = name;
    }

    private static LocalFolderTrack? ExtractLocalTrack(object? obj) => obj switch
    {
        LocalSongRow row => row.Track,
        LocalFolderTrack track => track,
        _ => null
    };

    private async void ChooseLocalFolderClicked(object sender, RoutedEventArgs args) => await LoadLocalFolderAsync(choose: true, append: false);
    private async void AddLocalFolderClicked(object sender, RoutedEventArgs args)
    {
        ShowSection(LibrarySection);
        await LoadLocalFolderAsync(choose: true, append: true);
    }

    private async void RestoreLocalFolder(object sender, RoutedEventArgs args)
    {
        Shell.Loaded -= RestoreLocalFolder;
        await LoadLocalFolderAsync(choose: false);
        if (!string.IsNullOrWhiteSpace(_launchAudioPath) && File.Exists(_launchAudioPath))
        {
            string target = _launchAudioPath;
            _launchAudioPath = null;
            _driveNoticeForPlayback = false;
            UpdateNowDriveStatus();
            await RunCommandAsync(() => Task.Run(() => OpenLocalPlayback(target)));
        }
        else
        {
            await RestoreLastPlaybackSessionAsync();
        }
    }

    private async Task<string?> LoadLocalFolderAsync(bool choose, bool append = false)
    {
        if (_closing || _localFolderScan is not null) return null;
        using var scan = new CancellationTokenSource();
        _localFolderScan = scan;
        UpdateDriveControls();
        try
        {
            string[] folders;
            if (choose)
            {
                string? picked = (await new FolderPicker(AppWindow.Id).PickSingleFolderAsync())?.Path;
                if (picked is null || _closing) return null;
                folders = append
                    ? _localFolders.Append(picked).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
                    : [picked];
            }
            else
            {
                folders = await Task.Run(() => LocalMusicFolder.LoadFolders(LocalFolderChoiceFile), scan.Token);
                if (folders.Length == 0 || _closing) return null;
                ShowLocalFolderPath(folders[0]);
            }

            LocalFolderStatus.Text = "Đang đọc thư mục…";
            var tracks = await Task.Run(() =>
            {
                var items = LocalMusicFolder.ReadMultiple(folders, scan.Token);
                scan.Token.ThrowIfCancellationRequested();
                if (choose) LocalMusicFolder.SaveFolders(LocalFolderChoiceFile, folders);
                return EnrichLocalTrackTags(items, scan.Token);
            }, scan.Token);
            if (_closing) return null;
            _localFolders = folders;
            StartWatchingLocalFolders(folders);
            SetLocalFolder(folders[0], tracks);
            return folders[0];
        }
        catch (OperationCanceledException) when (scan.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or COMException)
        {
            if (!_closing)
            {
                LocalFolderStatus.Text = !choose ? "Không mở được thư mục đã lưu. Hãy kết nối lại ổ đĩa hoặc chọn thư mục khác." :
                    _localFolderPath is null ? "Không đọc hoặc lưu được thư mục vừa chọn. Hãy thử lại." :
                    "Không đọc hoặc lưu được thư mục mới. Đang giữ thư mục trước đó.";
            }
        }
        finally
        {
            _localFolderScan = null;
            if (!_closing) UpdateDriveControls();
        }
        return null;
    }

    private LocalFolderTrack[] EnrichLocalTrackTags(LocalFolderTrack[] tracks, CancellationToken token)
    {
        Dictionary<string, LocalFolderTrack> cached;
        try
        {
            cached = _localLibraryCache.ReadAll();
        }
        catch
        {
            cached = new Dictionary<string, LocalFolderTrack>(StringComparer.OrdinalIgnoreCase);
        }

        var enriched = new LocalFolderTrack[tracks.Length];
        var toPersist = new List<LocalFolderTrack>();
        for (int i = 0; i < tracks.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var track = tracks[i];
            if (cached.TryGetValue(track.Path, out var hit) &&
                hit.LastWriteTimeUtc.Ticks == track.LastWriteTimeUtc.Ticks)
            {
                enriched[i] = hit with { RelativePath = track.RelativePath };
                continue;
            }
            try
            {
                using var file = TagLib.File.Create(track.Path, TagLib.ReadStyle.Average);
                var tags = AudioFileTags.FromTag(file.Tag);
                var props = file.Properties;
                string ext = System.IO.Path.GetExtension(track.Path).TrimStart('.').ToUpperInvariant();
                string? quality = props.AudioSampleRate > 0 && props.BitsPerSample > 0
                    ? $"{ext} {props.BitsPerSample}/{props.AudioSampleRate / 1000d:0.#}"
                    : props.AudioSampleRate > 0 ? $"{ext} {props.AudioSampleRate / 1000d:0.#}k" : ext;
                string? duration = props.Duration > TimeSpan.Zero ? FormatTime(props.Duration) : null;
                var updated = track with
                {
                    TagTitle = tags.Title,
                    Artist = tags.Artist ?? tags.AlbumArtist,
                    Album = tags.Album,
                    AlbumArtist = tags.AlbumArtist,
                    DiscNumber = tags.DiscNumber,
                    TrackNumber = tags.TrackNumber,
                    BitsPerSample = props.BitsPerSample,
                    SampleRate = props.AudioSampleRate,
                    Quality = quality,
                    DurationText = duration,
                    GenreTags = tags.GenreTags
                };
                enriched[i] = updated;
                toPersist.Add(updated);
            }
            catch (Exception error) when (AudioFileTags.IsReadError(error) || error is COMException)
            {
                enriched[i] = track;
            }
        }

        if (toPersist.Count > 0)
        {
            try { _localLibraryCache.UpsertBatch(toPersist); }
            catch (Exception error) { Debug.WriteLine(error); }
        }
        return enriched;
    }

    private const int MaxCoverCacheEntries = 200;
    private readonly Dictionary<(string Path, int Width), Microsoft.UI.Xaml.Media.Imaging.BitmapImage?> _coverCache = new();
    private readonly LinkedList<(string Path, int Width)> _coverCacheOrder = new();

    private bool TryGetCachedCover(string path, int width, out Microsoft.UI.Xaml.Media.Imaging.BitmapImage? bitmap)
    {
        var key = (path.ToUpperInvariant(), width);
        if (_coverCache.TryGetValue(key, out bitmap))
        {
            return true;
        }
        return false;
    }

    private void PutCachedCover(string path, int width, Microsoft.UI.Xaml.Media.Imaging.BitmapImage? bitmap)
    {
        var key = (path.ToUpperInvariant(), width);
        if (_coverCache.ContainsKey(key))
        {
            _coverCache[key] = bitmap;
            return;
        }
        if (_coverCacheOrder.Count >= MaxCoverCacheEntries && _coverCacheOrder.First is { } oldest)
        {
            _coverCache.Remove(oldest.Value);
            _coverCacheOrder.RemoveFirst();
        }
        _coverCache[key] = bitmap;
        _coverCacheOrder.AddLast(key);
    }

    private void InvalidateCoverCache(string path)
    {
        string upper = path.ToUpperInvariant();
        var node = _coverCacheOrder.First;
        while (node is not null)
        {
            var next = node.Next;
            if (string.Equals(node.Value.Path, upper, StringComparison.Ordinal))
            {
                _coverCache.Remove(node.Value);
                _coverCacheOrder.Remove(node);
            }
            node = next;
        }
    }

    private async void LocalCoverChanged(FrameworkElement sender, DataContextChangedEventArgs? args)
    {
        if (sender is not Image image) return;
        image.Source = null;
        object? expectedContext = args is not null ? args.NewValue : image.DataContext;
        string? audioPath = expectedContext switch
        {
            LocalSongRow row => row.Path,
            LocalFolderTrack localTrack => localTrack.Path,
            LocalLibraryCard card => card.CoverTrack?.Path,
            PlaylistSong song => song.Track?.Path ?? (File.Exists(song.Path) ? song.Path : null),
            _ => null
        };
        if (string.IsNullOrWhiteSpace(audioPath)) return;
        int decodeWidth = expectedContext is LocalLibraryCard ? 320 : 128;
        if (TryGetCachedCover(audioPath, decodeWidth, out var cached))
        {
            image.Source = cached;
            return;
        }
        try
        {
            var bytes = await Task.Run(() =>
            {
                using var file = TagLib.File.Create(audioPath, TagLib.ReadStyle.None);
                return ReadCoverBytes(file.Tag);
            });
            if (_closing) return;
            if (bytes is null)
            {
                PutCachedCover(audioPath, decodeWidth, null);
                return;
            }
            var bitmap = await DecodeCoverAsync(bytes, decodeWidth);
            if (_closing) return;
            PutCachedCover(audioPath, decodeWidth, bitmap);
            if (ReferenceEquals(image.DataContext, expectedContext))
            {
                image.Source = bitmap;
            }
        }
        catch (Exception error) when (AudioFileTags.IsReadError(error) || error is COMException)
        {
            Debug.WriteLine(error);
        }
    }

    private void StartWatchingLocalFolders(string[] folders)
    {
        DisposeFolderWatchers();
        if (_folderWatchTimer is null)
        {
            _folderWatchTimer = DispatcherQueue.CreateTimer();
            _folderWatchTimer.Interval = TimeSpan.FromMilliseconds(900);
            _folderWatchTimer.IsRepeating = false;
            _folderWatchTimer.Tick += async (_, _) =>
            {
                if (!_closing && _localFolderScan is null)
                {
                    await LoadLocalFolderAsync(choose: false);
                }
            };
        }

        foreach (string folder in folders)
        {
            if (!Directory.Exists(folder)) continue;
            try
            {
                var watcher = new FileSystemWatcher(folder)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.DirectoryName,
                    EnableRaisingEvents = true
                };
                void OnFsEvent(object s, FileSystemEventArgs e)
                {
                    if (_closing) return;
                    string ext = Path.GetExtension(e.FullPath);
                    if (ext.Length == 0 || Aurelia.Audio.LocalPlayer.IsSupportedExtension(ext))
                    {
                        DispatcherQueue.TryEnqueue(() =>
                        {
                            if (!_closing && _folderWatchTimer is not null)
                            {
                                _folderWatchTimer.Stop();
                                _folderWatchTimer.Start();
                            }
                        });
                    }
                }
                watcher.Created += OnFsEvent;
                watcher.Deleted += OnFsEvent;
                watcher.Renamed += (s, e) => OnFsEvent(s, e);
                _folderWatchers.Add(watcher);
            }
            catch (Exception error)
            {
                Debug.WriteLine(error);
            }
        }
    }

    private static bool IsPathInsideFolder(string candidate, string root)
    {
        string fullCandidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate));
        string fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        return string.Equals(fullCandidate, fullRoot, StringComparison.OrdinalIgnoreCase) ||
            fullCandidate.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private async Task ReloadLocalFolderAfterDownloadAsync(string targetFolder)
    {
        if (_closing) return;
        bool covered = _localFolders.Any(root => IsPathInsideFolder(targetFolder, root));
        if (!covered)
        {
            string[] updated = _localFolders.Append(Path.GetFullPath(targetFolder))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            _localFolders = updated;
            await Task.Run(() => LocalMusicFolder.SaveFolders(LocalFolderChoiceFile, updated));
        }

        _folderWatchTimer?.Stop();
        if (_localFolderScan is { } running)
        {
            running.Cancel();
            for (int i = 0; i < 40 && _localFolderScan is not null; i++)
            {
                await Task.Delay(50);
            }
        }
        if (!_closing)
        {
            await LoadLocalFolderAsync(choose: false);
        }
    }

    private void DisposeFolderWatchers()
    {
        _folderWatchTimer?.Stop();
        foreach (var watcher in _folderWatchers)
        {
            watcher.EnableRaisingEvents = false;
            watcher.Dispose();
        }
        _folderWatchers.Clear();
    }

    private void SetLocalFolder(string path, LocalFolderTrack[] tracks)
    {
        _localFolderPath = path;
        _localFolderTracks = tracks;
        _localFolderName = _localFolders.Length > 1
            ? $"{_localFolders.Length} thư mục nhạc"
            : Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        if (_localFolderName.Length == 0) _localFolderName = path;
        ShowLocalFolderPath(path);
        string folderDesc = _localFolders.Length > 1 ? $"{_localFolders.Length} thư mục" : path;
        LocalFolderStatus.Text = tracks.Length == 0 ? "Thư mục này chưa có file nhạc hỗ trợ." : $"{tracks.Length} bài hát · {folderDesc}";
        RefreshLocalSubfolderFilter();
        RenderUnifiedLibrary();
        RefreshFavoritesView();
        RefreshPlaylistLibrary();
    }

    private void ShowLocalFolderPath(string path)
    {
        LocalFolderPath.Text = path;
        LocalFolderPath.Visibility = Visibility.Collapsed;
    }

    private async void LocalFolderTrackClicked(object sender, ItemClickEventArgs args)
    {
        if (ExtractLocalTrack(args.ClickedItem) is not { } track) return;
        var list = LocalFolderFiles.ItemsSource is LocalSongRow[] rows
            ? rows.Select(r => r.Track).ToArray()
            : _localFolderTracks;
        int index = Array.IndexOf(list, track);
        if (index < 0)
        {
            list = _localFolderTracks;
            index = Array.IndexOf(list, track);
        }
        if (index >= 0)
        {
            await PlayLocalFolderTrackAsync(new LocalFolderQueue(_localFolderName, list, index));
        }
    }

    private async Task PlayLocalFolderTrackAsync(LocalFolderQueue queue, string? automaticOutput = null, bool? previous = null)
    {
        if (_closing || _busy) return;
        var track = previous.HasValue ? queue.Peek(previous.Value) : queue.Current;
        if (track is null) return;
        _driveNoticeForPlayback = false;
        UpdateNowDriveStatus();
        await RunCommandAsync(async () =>
        {
            await Task.Run(() => OpenLocalPlayback(track.Path, automaticOutput: automaticOutput));
            if (previous.HasValue) queue.Move(previous.Value);
            queue.SetShuffle(_shufflePlayback);
            _localQueue = queue;
            RememberLocalTrack(track.Path);
            if (!_closing)
            {
                RefreshPlayerQueue();
                if (LocalFolderFiles.ItemsSource is LocalSongRow[] visibleRows)
                {
                    var match = visibleRows.FirstOrDefault(r => string.Equals(r.Path, track.Path, StringComparison.OrdinalIgnoreCase));
                    if (match is not null) LocalFolderFiles.SelectedItem = match;
                }
            }
        });
    }

    private void PlayNextLocalTrackClicked(object sender, RoutedEventArgs args)
    {
        if (ExtractLocalTrack((sender as FrameworkElement)?.Tag) is not { } track) return;
        if (_localQueue is null)
        {
            _localQueue = new LocalFolderQueue(_localFolderName, [track], 0);
        }
        else
        {
            _localQueue.InsertNext(track);
        }
        RefreshPlayerQueue();
        ShowDriveStatus(InfoBarSeverity.Informational, $"Sẽ phát tiếp theo: {track.DisplayTitle}");
    }

    private void AddToQueueLocalTrackClicked(object sender, RoutedEventArgs args)
    {
        if (ExtractLocalTrack((sender as FrameworkElement)?.Tag) is not { } track) return;
        if (_localQueue is null)
        {
            _localQueue = new LocalFolderQueue(_localFolderName, [track], 0);
        }
        else
        {
            _localQueue.Append(track);
        }
        RefreshPlayerQueue();
        ShowDriveStatus(InfoBarSeverity.Informational, $"Đã thêm vào cuối hàng đợi: {track.DisplayTitle}");
    }

    private void OpenTrackFolderClicked(object sender, RoutedEventArgs args)
    {
        if (ExtractLocalTrack((sender as FrameworkElement)?.Tag) is { } track && File.Exists(track.Path))
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{track.Path}\"") { UseShellExecute = true });
        }
    }

    private async void LocalTrackFavoriteClicked(object sender, RoutedEventArgs args)
    {
        if (ExtractLocalTrack((sender as FrameworkElement)?.Tag) is { } track && _favorites is not null)
        {
            string key = "local:" + track.Path.ToUpperInvariant();
            await SetFavoriteStateAsync(key, !_favorites.Contains(key));
        }
    }

    private async Task MoveLocalQueueAsync(bool previous, bool automatic)
    {
        if (_localQueue is not { } queue || queue.Peek(previous) is null) return;
        string? output = automatic ? _player.OutputDeviceId : null;
        if (automatic && output is null) return;
        if (automatic) _localQueue = null;
        await PlayLocalFolderTrackAsync(queue, output, previous);
    }
}
