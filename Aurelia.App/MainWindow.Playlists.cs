using System.Text.Json;
using Aurelia.App.Drive;
using Microsoft.Data.Sqlite;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace Aurelia.App;

public sealed partial class MainWindow
{
    private readonly DrivePlaylistStore _playlistStore = new(Path.Combine(DataDirectory, "library.db"));
    private IReadOnlyList<DrivePlaylist> _playlists = [];
    private IReadOnlyList<DriveGenrePlaylist> _genrePlaylists = [];
    private string? _openPlaylistId;
    private string? _openGenreKey;
    private bool _playlistsLoaded;
    private bool _playlistBusy;

    private bool BrowsingGenres => PlaylistTabs.SelectedItem == GenrePlaylistTab;
    private DrivePlaylist? OpenPersonalPlaylist => _playlists.FirstOrDefault(list => list.Id == _openPlaylistId);
    private DriveGenrePlaylist? OpenGenrePlaylist => _openGenreKey is { } key
        ? _genrePlaylists.FirstOrDefault(list => StringComparer.OrdinalIgnoreCase.Equals(list.Key, key)) : null;

    private sealed record PlaylistCard(string Key, string Name, IReadOnlyList<DriveTrackId> Ids, DriveLibraryCard Art)
    {
        public string CountLabel => $"{Ids.Count} bài hát";
        public string Label => $"{Name} · {CountLabel}";
    }

    private sealed record PlaylistSong(DriveTrackId Id, DriveLibraryEntry? Entry, int Index, int Count, bool Editable)
    {
        public string Title => Entry?.Title ?? "Bài không còn trong thư viện";
        public string Credits => Entry?.Credits ?? "Tham chiếu đã lưu";
        public bool Available => Entry is not null;
        public bool CanMoveUp => Index > 0;
        public bool CanMoveDown => Index + 1 < Count;
        public Visibility EditVisibility => Editable ? Visibility.Visible : Visibility.Collapsed;
        public string PlayName => $"Phát từ bài {Title}";
        public string UpName => $"Chuyển lên · {Title}";
        public string DownName => $"Chuyển xuống · {Title}";
        public string RemoveName => $"Bỏ khỏi playlist · {Title}";
    }

    private async Task OpenPlaylistsAsync()
    {
        RenderPlaylists();
        if (await RunPlaylistChangeAsync(() => _playlistStore.ReadAll(), lists =>
        {
            _playlists = lists;
            _playlistsLoaded = true;
        }))
        {
            RenderPlaylists();
        }

        if (!_closing && BrowsingGenres)
        {
            await ReadCachedGenresAsync();
        }
    }

    private async void PlaylistTabChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (PlaylistCards is null)
        {
            return;
        }
        PlaylistNotice.IsOpen = false;
        RenderPlaylists();
        if (BrowsingGenres)
        {
            await ReadCachedGenresAsync();
        }
    }

    private void PlaylistCardClicked(object sender, ItemClickEventArgs args)
    {
        if (_playlistBusy || args.ClickedItem is not PlaylistCard card)
        {
            return;
        }
        if (BrowsingGenres)
        {
            _openGenreKey = card.Key;
        }
        else
        {
            _openPlaylistId = card.Key;
        }
        PlaylistNotice.IsOpen = false;
        RenderPlaylists();
        PlaylistBackButton.Focus(FocusState.Programmatic);
    }

    private void PlaylistBackClicked(object sender, RoutedEventArgs args)
    {
        string? key = BrowsingGenres ? _openGenreKey : _openPlaylistId;
        if (BrowsingGenres)
        {
            _openGenreKey = null;
        }
        else
        {
            _openPlaylistId = null;
        }
        PlaylistNotice.IsOpen = false;
        RenderPlaylists();
        var card = PlaylistCards.Items.OfType<PlaylistCard>().FirstOrDefault(item => item.Key == key);
        if (card is not null)
        {
            PlaylistCards.ScrollIntoView(card);
            PlaylistCards.UpdateLayout();
        }
        if (card is null || PlaylistCards.ContainerFromItem(card) is not Control control || !control.Focus(FocusState.Programmatic))
        {
            PlaylistTabs.SelectedItem?.Focus(FocusState.Programmatic);
        }
    }

    private void RenderPlaylists(DriveTrackId? focusSong = null)
    {
        bool genres = BrowsingGenres;
        var personal = genres ? null : OpenPersonalPlaylist;
        var genre = genres ? OpenGenrePlaylist : null;
        var tracks = personal?.Tracks ?? genre?.Tracks;
        var library = _driveLibrary.Tracks.ToDictionary(entry => entry.Track.Id);
        PlaylistOverview.Visibility = tracks is null ? Visibility.Visible : Visibility.Collapsed;
        PlaylistDetail.Visibility = tracks is null ? Visibility.Collapsed : Visibility.Visible;
        NewPlaylistButton.Visibility = genres ? Visibility.Collapsed : Visibility.Visible;
        RenamePlaylistButton.Visibility = genres ? Visibility.Collapsed : Visibility.Visible;
        AddPlaylistTrackButton.Visibility = RenamePlaylistButton.Visibility;
        CopyGenrePlaylistButton.Visibility = genres ? Visibility.Visible : Visibility.Collapsed;
        PlaylistGenreNote.Visibility = genres && tracks is null ? Visibility.Visible : Visibility.Collapsed;
        PlaylistGenreNote.Text = GenrePlaylistMessage();
        if (tracks is null)
        {
            PlaylistCard BuildCard(string key, string name, IReadOnlyList<DriveTrackId> ids) => new(key, name, ids,
                new DriveLibraryCard(name, $"{ids.Count} bài hát", ids.Where(library.ContainsKey).Select(id => library[id]).ToArray()));
            var cards = genres ? _genrePlaylists.Select(list => BuildCard(list.Key, list.Name, list.Tracks)).ToArray() :
                _playlists.Select(list => BuildCard(list.Id, list.Name, list.Tracks)).ToArray();
            PlaylistCards.ItemsSource = cards;
            PlaylistCards.Visibility = cards.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            PlaylistEmpty.Visibility = cards.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            PlaylistEmpty.Text = genres ? "Thêm FLAC từ Google Drive để tạo nhóm thể loại." :
                _playlistsLoaded ? "Bạn chưa tạo playlist nào." : "Chưa đọc được playlist.";
        }
        else
        {
            PlaylistTitle.Text = personal?.Name ?? genre!.Name;
            PlaylistTrackCount.Text = $"{tracks.Count} bài hát";
            PlaylistSongsEmpty.Visibility = tracks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            PlaylistSongs.Visibility = tracks.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            var rows = tracks.Select((id, index) => new PlaylistSong(id, library.GetValueOrDefault(id), index, tracks.Count, !genres)).ToArray();
            if (PlaylistSongs.ItemsSource is not PlaylistSong[] current || !current.SequenceEqual(rows))
            {
                PlaylistSongs.ItemsSource = rows;
            }
            if (focusSong is { } requested && PlaylistSongs.Items.OfType<PlaylistSong>().FirstOrDefault(row => row.Id == requested) is { } song)
            {
                PlaylistSongs.ScrollIntoView(song);
                PlaylistSongs.UpdateLayout();
                if (PlaylistSongs.ContainerFromItem(song) is { } container && FocusManager.FindFirstFocusableElement(container) is UIElement first)
                {
                    first.Focus(FocusState.Programmatic);
                }
            }
        }

        UpdatePlaylistControls();
    }

    private void RefreshPlaylistLibrary()
    {
        _genrePlaylists = DriveGenrePlaylist.FromLibrary(_driveLibrary.Tracks);
        if (PlaylistSection.Visibility == Visibility.Visible)
        {
            RenderPlaylists();
        }
    }

    private void UpdatePlaylistControls()
    {
        bool editable = !_closing && _playlistsLoaded && !_playlistBusy;
        PlaylistTabs.IsEnabled = !_playlistBusy;
        NewPlaylistButton.IsEnabled = editable;
        PlaylistBackButton.IsEnabled = !_playlistBusy;
        RenamePlaylistButton.IsEnabled = editable;
        AddPlaylistTrackButton.IsEnabled = editable && !_libraryLoading && _driveLibrary.Count > 0;
        CopyGenrePlaylistButton.IsEnabled = editable;
        PlayPlaylistButton.IsEnabled = !_playlistBusy && CanStartPlaylistPlayback &&
            PlaylistSongs.Items.OfType<PlaylistSong>().Any(song => song.Available);
    }

    private bool CanStartPlaylistPlayback => !_closing && !_busy && !_libraryLoading && _driveCancellation is null;

    private async void NewPlaylistClicked(object sender, RoutedEventArgs args) => await EditPlaylistNameAsync(null);

    private async void RenamePlaylistClicked(object sender, RoutedEventArgs args)
    {
        if (OpenPersonalPlaylist is { } list)
        {
            await EditPlaylistNameAsync(list);
        }
    }

    private async Task EditPlaylistNameAsync(DrivePlaylist? original)
    {
        if (!_playlistsLoaded || _playlistBusy || Shell.XamlRoot is not { } root)
        {
            return;
        }
        var field = new TextBox { Header = "Tên playlist", MaxLength = DrivePlaylistStore.NameLimit, Text = original?.Name ?? "" };
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetLiveSetting(error, AutomationLiveSetting.Polite);
        var content = new StackPanel { Spacing = 6 };
        content.Children.Add(field);
        content.Children.Add(error);
        var dialog = new ContentDialog
        {
            XamlRoot = root, RequestedTheme = Shell.RequestedTheme, Content = content,
            Title = original is null ? "Tạo playlist" : "Đổi tên playlist", PrimaryButtonText = "Lưu playlist",
            CloseButtonText = "Hủy", DefaultButton = ContentDialogButton.Primary,
        };
        string name = "";
        dialog.PrimaryButtonClick += (_, args) =>
        {
            try
            {
                name = DrivePlaylistStore.NormalizeName(field.Text);
                if (_playlists.Any(list => list.Id != original?.Id && string.Equals(list.Name, name, StringComparison.OrdinalIgnoreCase)))
                {
                    throw new ArgumentException("Tên playlist này đã được dùng.");
                }
            }
            catch (ArgumentException exception)
            {
                args.Cancel = true;
                error.Text = exception.Message;
                field.Focus(FocusState.Programmatic);
            }
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary && !_closing)
        {
            await SavePlaylistAsync(original is null ? () => _playlistStore.Create(name, []) :
                () => _playlistStore.Update(original, name, original.Tracks));
        }
    }

    private async void AddPlaylistTrackClicked(object sender, RoutedEventArgs args)
    {
        if (OpenPersonalPlaylist is not { } list || _playlistBusy || Shell.XamlRoot is not { } root)
        {
            return;
        }
        var inList = list.Tracks.ToHashSet();
        var available = _driveLibrary.Tracks.Where(row => !inList.Contains(row.Track.Id)).ToArray();
        if (available.Length == 0)
        {
            ReportPlaylist("Các bài trong thư viện đều đã có trong playlist.", InfoBarSeverity.Informational);
            return;
        }
        var search = new TextBox { Header = "Tìm bài trong thư viện", PlaceholderText = "Bài hát, nghệ sĩ, album" };
        var tracks = new ListView { MaxHeight = 260, SelectionMode = ListViewSelectionMode.Multiple, DisplayMemberPath = nameof(DriveLibraryEntry.Label) };
        AutomationProperties.SetName(tracks, "Chọn bài để thêm");
        var content = new StackPanel { Spacing = 8 };
        content.Children.Add(search);
        content.Children.Add(tracks);
        var dialog = new ContentDialog
        {
            XamlRoot = root, RequestedTheme = Shell.RequestedTheme, Content = content, Title = "Thêm bài",
            PrimaryButtonText = "Thêm bài", CloseButtonText = "Hủy", IsPrimaryButtonEnabled = false,
            DefaultButton = ContentDialogButton.Primary,
        };
        var chosen = new List<DriveTrackId>();
        bool filtering = false;
        void ApplySearch()
        {
            string query = DriveLibraryFilter.SearchKey(search.Text);
            var visible = available.Where(row => DriveLibraryFilter.SearchKey(row.Label).Contains(query, StringComparison.Ordinal)).ToArray();
            filtering = true;
            tracks.ItemsSource = visible;
            foreach (var row in visible.Where(row => chosen.Contains(row.Track.Id))) tracks.SelectedItems.Add(row);
            filtering = false;
        }
        search.TextChanged += (_, _) => ApplySearch();
        tracks.SelectionChanged += (_, change) =>
        {
            if (filtering) return;
            foreach (var row in change.RemovedItems.OfType<DriveLibraryEntry>()) chosen.Remove(row.Track.Id);
            foreach (var row in change.AddedItems.OfType<DriveLibraryEntry>()) chosen.Add(row.Track.Id);
            dialog.IsPrimaryButtonEnabled = chosen.Count > 0;
        };
        ApplySearch();
        if (await dialog.ShowAsync() == ContentDialogResult.Primary && chosen.Count > 0 && !_closing)
        {
            await SavePlaylistAsync(() => _playlistStore.Update(list, list.Name, [.. list.Tracks, .. chosen]), chosen[0]);
        }
    }

    private async void MovePlaylistSongUpClicked(object sender, RoutedEventArgs args) => await EditPlaylistSongAsync(sender, -1);
    private async void MovePlaylistSongDownClicked(object sender, RoutedEventArgs args) => await EditPlaylistSongAsync(sender, 1);
    private async void RemovePlaylistSongClicked(object sender, RoutedEventArgs args) => await EditPlaylistSongAsync(sender, 0);

    private async Task EditPlaylistSongAsync(object sender, int direction)
    {
        if (BrowsingGenres || OpenPersonalPlaylist is not { } list || sender is not Button { Tag: PlaylistSong song }) return;
        var ids = list.Tracks.ToList();
        int index = ids.IndexOf(song.Id);
        int next = index + direction;
        if (index < 0 || next < 0 || next >= ids.Count) return;
        DriveTrackId? focus = song.Id;
        if (direction == 0)
        {
            ids.RemoveAt(index);
            focus = ids.Count > 0 ? ids[Math.Min(index, ids.Count - 1)] : null;
        }
        else
        {
            (ids[index], ids[next]) = (ids[next], ids[index]);
        }
        await SavePlaylistAsync(() => _playlistStore.Update(list, list.Name, ids), focus);
    }

    private async Task SavePlaylistAsync(Func<DrivePlaylist?> write, DriveTrackId? focus = null)
    {
        bool conflict = false;
        if (await RunPlaylistChangeAsync(() =>
        {
            var saved = write();
            return (saved, Lists: saved is null ? _playlistStore.ReadAll() : null);
        }, result =>
        {
            if (result.saved is { } saved)
            {
                _playlists = _playlists.Where(list => list.Id != saved.Id).Append(saved)
                    .OrderBy(list => list.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
                _openPlaylistId = saved.Id;
                PlaylistTabs.SelectedItem = PersonalPlaylistTab;
            }
            else
            {
                _playlists = result.Lists!;
                conflict = true;
            }
        }))
        {
            RenderPlaylists(focus);
            if (conflict)
            {
                ReportPlaylist("Tên đã được dùng hoặc playlist vừa được sửa ở cửa sổ khác. Danh sách đã được tải lại.", InfoBarSeverity.Warning);
            }
        }
    }

    private async Task<bool> RunPlaylistChangeAsync<T>(Func<T> operation, Action<T> apply)
    {
        if (_playlistBusy || _closing) return false;
        _playlistBusy = true;
        PlaylistNotice.IsOpen = false;
        UpdatePlaylistControls();
        try
        {
            T result = await Task.Run(operation);
            if (_closing) return false;
            apply(result);
            return true;
        }
        catch (Exception error) when (error is SqliteException or IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            if (!_closing) ReportPlaylist("Không đọc hoặc lưu được playlist. Hãy thử lại.", InfoBarSeverity.Error);
            return false;
        }
        finally
        {
            _playlistBusy = false;
            if (!_closing) UpdatePlaylistControls();
        }
    }

    private void ReportPlaylist(string message, InfoBarSeverity severity)
    {
        PlaylistNotice.Message = message;
        PlaylistNotice.Severity = severity;
        PlaylistNotice.IsOpen = true;
    }

    private async void PlayPlaylistClicked(object sender, RoutedEventArgs args) => await StartPlaylistAsync(null);

    private async void PlaylistSongClicked(object sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: PlaylistSong { Available: true } song }) await StartPlaylistAsync(song.Id);
    }

    private async Task StartPlaylistAsync(DriveTrackId? requested)
    {
        if (!CanStartPlaylistPlayback || _playlistBusy) return;
        var tracks = PlaylistSongs.Items.OfType<PlaylistSong>().Where(song => song.Available).Select(song => song.Entry!.Track).ToArray();
        var start = requested is { } id ? tracks.FirstOrDefault(track => track.Id == id) : tracks.FirstOrDefault();
        if (start is null) return;
        var queue = new DrivePlaybackQueue(tracks, start, PlaylistTitle.Text);
        await PlayWithDriveQueueAsync(start, queue);
        UpdateNowQueue();
    }
}
