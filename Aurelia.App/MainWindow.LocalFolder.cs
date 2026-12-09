using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;

namespace Aurelia.App;

public sealed partial class MainWindow
{
    private CancellationTokenSource? _localFolderScan;
    private LocalFolderTrack[] _localFolderTracks = [];
    private string? _localFolderPath;
    private string _localFolderName = "";
    private LocalFolderQueue? _localQueue;
    private static string LocalFolderChoiceFile => Path.Combine(DataDirectory, "music-folder.txt");

    private sealed class LocalFolderQueue(string name, LocalFolderTrack[] tracks, int index) : PlaybackQueue<LocalFolderTrack>(tracks, index)
    {
        public string Name { get; } = name;
    }

    private async void ChooseLocalFolderClicked(object sender, RoutedEventArgs args) => await LoadLocalFolderAsync(choose: true);

    private async void RestoreLocalFolder(object sender, RoutedEventArgs args)
    {
        Shell.Loaded -= RestoreLocalFolder;
        await LoadLocalFolderAsync(choose: false);
        await RestoreLastPlaybackSessionAsync();
    }

    private async Task<string?> LoadLocalFolderAsync(bool choose)
    {
        if (_closing || _localFolderScan is not null) return null;
        using var scan = new CancellationTokenSource();
        _localFolderScan = scan;
        UpdateDriveControls();
        try
        {
            string? path = choose ? (await new FolderPicker(AppWindow.Id).PickSingleFolderAsync())?.Path :
                await Task.Run(() => LocalMusicFolder.LoadChoice(LocalFolderChoiceFile), scan.Token);
            if (path is null || _closing) return null;

            if (!choose)
            {
                ShowLocalFolderPath(path);
            }

            LocalFolderStatus.Text = "Đang đọc thư mục…";
            var tracks = await Task.Run(() =>
            {
                var items = LocalMusicFolder.Read(path, scan.Token);
                scan.Token.ThrowIfCancellationRequested();
                if (choose) LocalMusicFolder.RememberChoice(LocalFolderChoiceFile, path);
                return EnrichLocalTrackTags(items, scan.Token);
            }, scan.Token);
            if (_closing) return null;
            SetLocalFolder(path, tracks);
            return path;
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

    private static LocalFolderTrack[] EnrichLocalTrackTags(LocalFolderTrack[] tracks, CancellationToken token)
    {
        var enriched = new LocalFolderTrack[tracks.Length];
        for (int i = 0; i < tracks.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var track = tracks[i];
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
                enriched[i] = track with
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
            }
            catch (Exception error) when (AudioFileTags.IsReadError(error) || error is COMException)
            {
                enriched[i] = track;
            }
        }
        return enriched;
    }

    private async void LocalCoverChanged(FrameworkElement sender, DataContextChangedEventArgs? args)
    {
        if (sender is not Image image) return;
        image.Source = null;
        object? expectedContext = args is not null ? args.NewValue : image.DataContext;
        LocalFolderTrack? track = expectedContext as LocalFolderTrack ?? (expectedContext as LocalLibraryCard)?.CoverTrack;
        if (track is null) return;
        try
        {
            var bytes = await Task.Run(() =>
            {
                using var file = TagLib.File.Create(track.Path, TagLib.ReadStyle.None);
                return ReadCoverBytes(file.Tag);
            });
            if (bytes is null || _closing || !ReferenceEquals(image.DataContext, expectedContext)) return;
            var bitmap = await DecodeCoverAsync(bytes, expectedContext is LocalLibraryCard ? 320 : 128);
            if (!_closing && ReferenceEquals(image.DataContext, expectedContext))
            {
                image.Source = bitmap;
            }
        }
        catch (Exception error) when (AudioFileTags.IsReadError(error) || error is COMException)
        {
            Debug.WriteLine(error);
        }
    }

    private void SetLocalFolder(string path, LocalFolderTrack[] tracks)
    {
        _localFolderPath = path;
        _localFolderTracks = tracks;
        _localFolderName = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        if (_localFolderName.Length == 0) _localFolderName = path;
        ShowLocalFolderPath(path);
        LocalFolderStatus.Text = tracks.Length == 0 ? "Thư mục này chưa có file nhạc hỗ trợ." : $"{tracks.Length} bài hát · {path}";
        RenderUnifiedLibrary();
        RefreshFavoritesView();
        RefreshPlaylistLibrary();
    }

    private void ShowLocalFolderPath(string path)
    {
        LocalFolderPath.Text = path;
        LocalFolderPath.Visibility = Visibility.Visible;
    }

    private async void LocalFolderTrackClicked(object sender, ItemClickEventArgs args)
    {
        if (args.ClickedItem is not LocalFolderTrack track) return;
        var list = LocalFolderFiles.ItemsSource as LocalFolderTrack[] ?? _localFolderTracks;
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
            if (!_closing) LocalFolderFiles.SelectedItem = track;
        });
    }

    private void OpenTrackFolderClicked(object sender, RoutedEventArgs args)
    {
        if (sender is MenuFlyoutItem { Tag: LocalFolderTrack track } && File.Exists(track.Path))
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{track.Path}\"") { UseShellExecute = true });
        }
    }

    private async void LocalTrackFavoriteClicked(object sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: LocalFolderTrack track } && _favorites is not null)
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
