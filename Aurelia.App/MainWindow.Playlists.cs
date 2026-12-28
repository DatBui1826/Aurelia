using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;

namespace Aurelia.App;

public sealed partial class MainWindow
{
    private readonly LocalPlaylistStore _localPlaylistStore = new(Path.Combine(DataDirectory, "local-playlists.json"));
    private IReadOnlyList<LocalPlaylist> _localPlaylists = [];
    private IReadOnlyList<LocalGenrePlaylist> _localGenrePlaylists = [];
    private string? _openPlaylistId;
    private string? _openGenreKey;
    private bool _playlistsLoaded;
    private bool _playlistBusy;

    private bool BrowsingGenres => PlaylistTabs.SelectedItem == GenrePlaylistTab;
    private LocalPlaylist? OpenPersonalPlaylist => _localPlaylists.FirstOrDefault(list => list.Id == _openPlaylistId);
    private LocalGenrePlaylist? OpenGenrePlaylist => _openGenreKey is { } key
        ? _localGenrePlaylists.FirstOrDefault(list => StringComparer.OrdinalIgnoreCase.Equals(list.Key, key)) : null;

    private sealed record PlaylistCard(string Key, string Name, int TrackCount, LocalFolderTrack? CoverTrack)
    {
        public string CountLabel => $"{TrackCount} bài hát";
        public string Label => $"{Name} · {CountLabel}";
    }

    private sealed record PlaylistSong(string Path, LocalFolderTrack? Track, int Index, int Count, bool Editable)
    {
        public string Title => Track?.DisplayTitle ?? System.IO.Path.GetFileNameWithoutExtension(Path);
        public string Credits => Track?.DisplayCredits ?? (File.Exists(Path) ? Path : "Không tìm thấy file trên máy");
        public bool Available => Track is not null || File.Exists(Path);
        public bool CanMoveUp => Index > 0;
        public bool CanMoveDown => Index + 1 < Count;
        public Visibility EditVisibility => Editable ? Visibility.Visible : Visibility.Collapsed;
        public string PlayName => $"Phát từ bài {Title}";
        public string UpName => $"Chuyển lên · {Title}";
        public string DownName => $"Chuyển xuống · {Title}";
        public string RemoveName => $"Bỏ khỏi playlist · {Title}";
    }

    private async Task PreloadSidebarPlaylistsAsync()
    {
        if (_playlistsLoaded || _closing) return;
        try
        {
            var lists = await Task.Run(_localPlaylistStore.ReadAll);
            if (_closing) return;
            _localPlaylists = lists;
            _playlistsLoaded = true;
            RefreshSidebarPlaylists();
        }
        catch
        {
        }
    }

    private void RefreshSidebarPlaylists()
    {
        if (SidebarPlaylistsList is null) return;
        SidebarPlaylistsList.Children.Clear();
        if (_localPlaylists.Count == 0)
        {
            SidebarPlaylistsList.Children.Add(new TextBlock
            {
                Text = "Chưa có playlist",
                FontSize = 11.5,
                Margin = new Thickness(6, 2, 6, 2),
                Foreground = GetThemeBrush("AureliaMutedBrush")
            });
            return;
        }

        foreach (var playlist in _localPlaylists)
        {
            var grid = new Grid { ColumnSpacing = 8 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var icon = new FontIcon { Glyph = "\uE90B", FontSize = 12, Foreground = GetThemeBrush("AureliaMutedBrush"), VerticalAlignment = VerticalAlignment.Center };
            var name = new TextBlock { Text = playlist.Name, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            var count = new TextBlock { Text = playlist.TrackPaths.Count.ToString(), FontSize = 11, Foreground = GetThemeBrush("AureliaMutedBrush"), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(name, 1);
            Grid.SetColumn(count, 2);
            grid.Children.Add(icon);
            grid.Children.Add(name);
            grid.Children.Add(count);

            var btn = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(8, 5, 8, 5),
                CornerRadius = new CornerRadius(8),
                Style = (Style)Application.Current.Resources["SubtleButtonStyle"],
                Content = grid
            };
            string playlistId = playlist.Id;
            btn.Click += (_, _) =>
            {
                _openPlaylistId = playlistId;
                PlaylistTabs.SelectedItem = PersonalPlaylistTab;
                ShowSection(PlaylistSection);
                RenderPlaylists();
            };
            SidebarPlaylistsList.Children.Add(btn);
        }
    }

    private async Task OpenPlaylistsAsync()
    {
        RenderPlaylists();
        if (await RunPlaylistChangeAsync(() => _localPlaylistStore.ReadAll(), lists =>
        {
            _localPlaylists = lists;
            _playlistsLoaded = true;
        }))
        {
            RenderPlaylists();
        }
    }

    private void RefreshPlaylistLibrary()
    {
        _localGenrePlaylists = LocalPlaylistStore.GroupByGenre(_localFolderTracks);
        if (PlaylistSection?.Visibility == Visibility.Visible)
        {
            RenderPlaylists();
        }
        UpdatePlaylistControls();
    }

    private void UpdatePlaylistControls()
    {
        bool ready = !_closing && !_playlistBusy;
        if (NewPlaylistButton is not null) NewPlaylistButton.IsEnabled = ready;
        if (ImportPlaylistButton is not null) ImportPlaylistButton.IsEnabled = ready;
        if (PlayerAddToPlaylistButton is not null)
        {
            PlayerAddToPlaylistButton.IsEnabled = ready && _openedLyricsTrack is { } t && File.Exists(t.AudioPath);
        }

        var personal = BrowsingGenres ? null : OpenPersonalPlaylist;
        var genre = BrowsingGenres ? OpenGenrePlaylist : null;
        int trackCount = personal?.TrackPaths.Count ?? genre?.Tracks.Count ?? 0;
        if (PlayPlaylistButton is not null) PlayPlaylistButton.IsEnabled = ready && !_busy && trackCount > 0;
        if (ExportPlaylistButton is not null) ExportPlaylistButton.IsEnabled = ready && trackCount > 0;
        if (RenamePlaylistButton is not null) RenamePlaylistButton.IsEnabled = ready && personal is not null;
        if (DeletePlaylistButton is not null) DeletePlaylistButton.IsEnabled = ready && personal is not null;
        if (AddPlaylistTrackButton is not null) AddPlaylistTrackButton.IsEnabled = ready && personal is not null && _localFolderTracks.Length > 0;
        if (CopyGenrePlaylistButton is not null) CopyGenrePlaylistButton.IsEnabled = ready && genre is { Tracks.Count: > 0 };
    }

    private void PlaylistTabChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (PlaylistCards is null) return;
        PlaylistNotice.IsOpen = false;
        RenderPlaylists();
    }

    private void PlaylistCardClicked(object sender, ItemClickEventArgs args)
    {
        if (_playlistBusy || args.ClickedItem is not PlaylistCard card) return;
        if (BrowsingGenres) _openGenreKey = card.Key;
        else _openPlaylistId = card.Key;
        PlaylistNotice.IsOpen = false;
        RenderPlaylists();
        PlaylistBackButton.Focus(FocusState.Programmatic);
    }

    private void PlaylistBackClicked(object sender, RoutedEventArgs args)
    {
        if (BrowsingGenres) _openGenreKey = null;
        else _openPlaylistId = null;
        PlaylistNotice.IsOpen = false;
        RenderPlaylists();
        PlaylistTabs.SelectedItem?.Focus(FocusState.Programmatic);
    }

    private void RenderPlaylists()
    {
        if (PlaylistCards is null || PlaylistOverview is null || PlaylistDetail is null) return;
        bool genres = BrowsingGenres;
        _localGenrePlaylists = LocalPlaylistStore.GroupByGenre(_localFolderTracks);

        var trackByPath = _localFolderTracks.ToDictionary(t => t.Path, t => t, StringComparer.OrdinalIgnoreCase);
        var personal = genres ? null : OpenPersonalPlaylist;
        var genre = genres ? OpenGenrePlaylist : null;
        bool inDetail = personal is not null || genre is not null;

        PlaylistOverview.Visibility = inDetail ? Visibility.Collapsed : Visibility.Visible;
        PlaylistDetail.Visibility = inDetail ? Visibility.Visible : Visibility.Collapsed;
        NewPlaylistButton.Visibility = genres ? Visibility.Collapsed : Visibility.Visible;
        RenamePlaylistButton.Visibility = genres ? Visibility.Collapsed : Visibility.Visible;
        DeletePlaylistButton.Visibility = RenamePlaylistButton.Visibility;
        AddPlaylistTrackButton.Visibility = RenamePlaylistButton.Visibility;
        CopyGenrePlaylistButton.Visibility = genres ? Visibility.Visible : Visibility.Collapsed;
        PlaylistGenreNote.Visibility = genres && !inDetail ? Visibility.Visible : Visibility.Collapsed;
        PlaylistGenreNote.Text = "Tự động nhóm từ tag thể loại (Genre) của các bài nhạc trong thư mục Trên máy.";

        if (!inDetail)
        {
            var cards = genres
                ? _localGenrePlaylists.Select(g => new PlaylistCard(g.Key, g.Name, g.Tracks.Count, g.Tracks.FirstOrDefault())).ToArray()
                : _localPlaylists.Select(p =>
                {
                    var cover = p.TrackPaths.Select(path => trackByPath.GetValueOrDefault(path)).FirstOrDefault(t => t is not null);
                    return new PlaylistCard(p.Id, p.Name, p.TrackPaths.Count, cover);
                }).ToArray();

            PlaylistCards.ItemsSource = cards;
            PlaylistCards.Visibility = cards.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            PlaylistEmpty.Visibility = cards.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            PlaylistEmpty.Text = genres
                ? (_localFolderTracks.Length == 0 ? "Chọn thư mục nhạc trên máy để tự động phân loại theo thể loại." : "Các file nhạc hiện tại chưa có tag thể loại (Genre).")
                : (_playlistsLoaded ? "Bạn chưa tạo playlist nào. Bấm Tạo playlist hoặc nút + trên thanh phát để tạo nhanh." : "Đang đọc playlist…");
        }
        else
        {
            var paths = personal is not null ? personal.TrackPaths : genre!.Tracks.Select(t => t.Path).ToArray();
            PlaylistTitle.Text = personal?.Name ?? genre!.Name;
            PlaylistTrackCount.Text = $"{paths.Count} bài hát";
            PlaylistSongsEmpty.Visibility = paths.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            PlaylistSongs.Visibility = paths.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            PlaylistSongs.ItemsSource = paths.Select((p, i) =>
                new PlaylistSong(p, trackByPath.GetValueOrDefault(p), i, paths.Count, !genres)).ToArray();
        }
        RefreshSidebarPlaylists();
        UpdatePlaylistControls();
    }

    private async void NewPlaylistClicked(object sender, RoutedEventArgs args)
    {
        if (_playlistBusy || Content.XamlRoot is not { } root) return;
        if (await PromptPlaylistNameAsync(root, "Tạo playlist mới", "", "Tạo") is not { } name) return;
        await SaveLocalPlaylistAsync(() => _localPlaylistStore.Create(name, []), created =>
        {
            _openPlaylistId = created.Id;
            ReportPlaylist($"Đã tạo playlist \"{created.Name}\".", InfoBarSeverity.Success);
        }, "Tên playlist này đã tồn tại.");
    }

    private async void ImportPlaylistClicked(object sender, RoutedEventArgs args)
    {
        if (_playlistBusy) return;
        try
        {
            var picker = new FileOpenPicker(AppWindow.Id);
            picker.FileTypeFilter.Add(".m3u8");
            picker.FileTypeFilter.Add(".m3u");
            if (await picker.PickSingleFileAsync() is not { } file || _closing) return;

            string text = await File.ReadAllTextAsync(file.Path, System.Text.Encoding.UTF8);
            string? baseDir = Path.GetDirectoryName(file.Path);
            string[] parsed = LocalPlaylistStore.ParseM3u8(text, baseDir);
            string[] existing = parsed.Where(File.Exists).ToArray();
            if (existing.Length == 0)
            {
                ReportPlaylist("Không tìm thấy bài hát hợp lệ nào trong file playlist đã chọn.", InfoBarSeverity.Warning);
                return;
            }

            string rawName = Path.GetFileNameWithoutExtension(file.Path);
            string safeName = string.IsNullOrWhiteSpace(rawName) ? "Playlist nhập" : LocalPlaylistStore.FitName(rawName);
            await SaveLocalPlaylistAsync(() => _localPlaylistStore.Create(safeName, existing, copy: true), created =>
            {
                _openPlaylistId = created.Id;
                PlaylistTabs.SelectedItem = PersonalPlaylistTab;
                ReportPlaylist($"Đã nhập \"{created.Name}\" ({created.TrackPaths.Count} bài).", InfoBarSeverity.Success);
            }, "Không thể nhập playlist.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            ReportPlaylist($"Không đọc được file playlist: {error.Message}", InfoBarSeverity.Error);
        }
    }

    private async void ExportPlaylistClicked(object sender, RoutedEventArgs args)
    {
        if (_playlistBusy) return;
        var personal = BrowsingGenres ? null : OpenPersonalPlaylist;
        var genre = BrowsingGenres ? OpenGenrePlaylist : null;
        string? name = personal?.Name ?? genre?.Name;
        IReadOnlyList<string>? paths = personal?.TrackPaths ?? genre?.Tracks.Select(t => t.Path).ToArray();
        if (name is null || paths is null || paths.Count == 0) return;

        try
        {
            char[] invalid = Path.GetInvalidFileNameChars();
            string fileBase = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
            if (fileBase.Length == 0) fileBase = "Aurelia-Playlist";

            var picker = new FileSavePicker(AppWindow.Id)
            {
                SuggestedFileName = fileBase,
                DefaultFileExtension = ".m3u8"
            };
            picker.FileTypeChoices.Add("Playlist M3U8", [".m3u8"]);
            if (await picker.PickSaveFileAsync() is not { } file || _closing) return;

            var byPath = _localFolderTracks.ToDictionary(t => t.Path, t => t.DisplayTitle, StringComparer.OrdinalIgnoreCase);
            string m3u8 = LocalPlaylistStore.FormatM3u8(name, paths, p => byPath.GetValueOrDefault(p));
            await File.WriteAllTextAsync(file.Path, m3u8, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            ReportPlaylist($"Đã xuất playlist \"{name}\" ra file .m3u8.", InfoBarSeverity.Success);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            ReportPlaylist($"Không xuất được file playlist: {error.Message}", InfoBarSeverity.Error);
        }
    }

    private async void RenamePlaylistClicked(object sender, RoutedEventArgs args)
    {
        if (_playlistBusy || OpenPersonalPlaylist is not { } playlist || Content.XamlRoot is not { } root) return;
        if (await PromptPlaylistNameAsync(root, "Đổi tên playlist", playlist.Name, "Lưu") is not { } name) return;
        await SaveLocalPlaylistAsync(() => _localPlaylistStore.Update(playlist.Id, name, playlist.TrackPaths), updated =>
        {
            ReportPlaylist($"Đã đổi tên thành \"{updated.Name}\".", InfoBarSeverity.Success);
        }, "Tên playlist đã trùng hoặc không còn tồn tại.");
    }

    private async void DeletePlaylistClicked(object sender, RoutedEventArgs args)
    {
        if (_playlistBusy || OpenPersonalPlaylist is not { } playlist || Content.XamlRoot is not { } root) return;
        var confirm = new ContentDialog
        {
            Title = "Xóa playlist?",
            Content = $"Bạn có chắc muốn xóa playlist \"{playlist.Name}\" ({playlist.TrackPaths.Count} bài)? File nhạc trên máy vẫn được giữ nguyên.",
            PrimaryButtonText = "Xóa playlist",
            CloseButtonText = "Hủy",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = root,
            RequestedTheme = Shell.RequestedTheme
        };
        if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;

        string deletedName = playlist.Name;
        if (await RunPlaylistChangeAsync(() =>
        {
            _localPlaylistStore.Delete(playlist.Id);
            return _localPlaylistStore.ReadAll();
        }, lists =>
        {
            _localPlaylists = lists;
            _openPlaylistId = null;
        }))
        {
            RenderPlaylists();
            ReportPlaylist($"Đã xóa playlist \"{deletedName}\".", InfoBarSeverity.Success);
        }
    }

    private async void AddPlaylistTrackClicked(object sender, RoutedEventArgs args)
    {
        if (_playlistBusy || OpenPersonalPlaylist is not { } playlist || Content.XamlRoot is not { } root) return;
        var existing = new HashSet<string>(playlist.TrackPaths, StringComparer.OrdinalIgnoreCase);
        var available = _localFolderTracks.Where(t => !existing.Contains(t.Path)).ToArray();
        if (available.Length == 0)
        {
            ReportPlaylist("Tất cả bài trong thư mục đã có trong playlist này.", InfoBarSeverity.Informational);
            return;
        }

        var list = new ListView
        {
            ItemsSource = available,
            DisplayMemberPath = nameof(LocalFolderTrack.Label),
            SelectionMode = ListViewSelectionMode.Multiple,
            MaxHeight = 320
        };
        var dialog = new ContentDialog
        {
            Title = $"Thêm bài vào \"{playlist.Name}\"",
            Content = list,
            PrimaryButtonText = "Thêm bài đã chọn",
            CloseButtonText = "Đóng",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = root,
            RequestedTheme = Shell.RequestedTheme
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        var chosen = list.SelectedItems.OfType<LocalFolderTrack>().Select(t => t.Path).ToArray();
        if (chosen.Length == 0) return;

        await SaveLocalPlaylistAsync(() => _localPlaylistStore.Update(playlist.Id, playlist.Name, playlist.TrackPaths.Concat(chosen)), _ =>
        {
            ReportPlaylist($"Đã thêm {chosen.Length} bài vào \"{playlist.Name}\".", InfoBarSeverity.Success);
        }, "Không cập nhật được playlist.");
    }

    private async void AddCurrentTrackToPlaylistClicked(object sender, RoutedEventArgs args)
    {
        if (_openedLyricsTrack is { } track && File.Exists(track.AudioPath))
        {
            await ShowQuickAddToPlaylistDialogAsync(track.AudioPath, NowTitle.Text);
        }
    }

    private async void AddLocalTrackToPlaylistClicked(object sender, RoutedEventArgs args)
    {
        if (ExtractLocalTrack((sender as FrameworkElement)?.Tag) is { } track)
        {
            await ShowQuickAddToPlaylistDialogAsync(track.Path, track.DisplayTitle);
        }
    }

    private async Task ShowQuickAddToPlaylistDialogAsync(string trackPath, string trackTitle)
    {
        if (_playlistBusy || Content.XamlRoot is not { } root) return;
        if (!_playlistsLoaded)
        {
            _localPlaylists = await Task.Run(_localPlaylistStore.ReadAll);
            _playlistsLoaded = true;
        }

        var existingBox = new ComboBox
        {
            Header = "Chọn playlist có sẵn",
            PlaceholderText = _localPlaylists.Count > 0 ? "Chọn một playlist…" : "Chưa có playlist nào",
            ItemsSource = _localPlaylists,
            DisplayMemberPath = nameof(LocalPlaylist.Name),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            IsEnabled = _localPlaylists.Count > 0
        };
        if (_localPlaylists.Count > 0) existingBox.SelectedIndex = 0;

        var newNameBox = new TextBox
        {
            Header = "Hoặc tạo playlist mới ngay",
            PlaceholderText = "Nhập tên để tạo mới và thêm bài này luôn…",
            MaxLength = LocalPlaylistStore.NameLimit
        };

        var panel = new StackPanel { Spacing = 10, MinWidth = 340 };
        panel.Children.Add(new TextBlock { Text = $"Bài hát: {trackTitle}", TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(existingBox);
        panel.Children.Add(newNameBox);

        var dialog = new ContentDialog
        {
            Title = "Thêm vào playlist",
            Content = panel,
            PrimaryButtonText = "Lưu",
            CloseButtonText = "Hủy",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = root,
            RequestedTheme = Shell.RequestedTheme
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        string newName = newNameBox.Text.Trim();
        if (newName.Length > 0)
        {
            await SaveLocalPlaylistAsync(() => _localPlaylistStore.Create(newName, [trackPath], copy: true), created =>
            {
                ReportPlaylist($"Đã tạo playlist \"{created.Name}\" và thêm \"{trackTitle}\".", InfoBarSeverity.Success);
            }, "Không tạo được playlist mới.");
        }
        else if (existingBox.SelectedItem is LocalPlaylist chosen)
        {
            await SaveLocalPlaylistAsync(() => _localPlaylistStore.AddTrack(chosen.Id, trackPath), updated =>
            {
                ReportPlaylist($"Đã thêm \"{trackTitle}\" vào \"{updated.Name}\".", InfoBarSeverity.Success);
            }, "Không thêm được bài vào playlist.");
        }
    }

    private async void PlayPlaylistClicked(object sender, RoutedEventArgs args)
    {
        await PlayOpenPlaylistFromIndexAsync(0);
    }

    private async void PlaylistSongClicked(object sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: PlaylistSong song })
        {
            await PlayOpenPlaylistFromIndexAsync(song.Index);
        }
    }

    private async Task PlayOpenPlaylistFromIndexAsync(int startIndex)
    {
        var personal = BrowsingGenres ? null : OpenPersonalPlaylist;
        var genre = BrowsingGenres ? OpenGenrePlaylist : null;
        string? name = personal?.Name ?? genre?.Name;
        if (name is null) return;

        var trackByPath = _localFolderTracks.ToDictionary(t => t.Path, t => t, StringComparer.OrdinalIgnoreCase);
        var tracks = (personal is not null
                ? personal.TrackPaths.Select(p => trackByPath.TryGetValue(p, out var t) ? t : File.Exists(p) ? new LocalFolderTrack(p, Path.GetFileName(p)) : null)
                : genre!.Tracks.Select(t => (LocalFolderTrack?)t))
            .OfType<LocalFolderTrack>()
            .ToArray();
        if (tracks.Length == 0) return;

        int safeIndex = Math.Clamp(startIndex, 0, tracks.Length - 1);
        await PlayLocalFolderTrackAsync(new LocalFolderQueue(name, tracks, safeIndex));
    }

    private async void MovePlaylistSongUpClicked(object sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: PlaylistSong song }) await ReorderPlaylistSongAsync(song.Index, song.Index - 1);
    }

    private async void MovePlaylistSongDownClicked(object sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: PlaylistSong song }) await ReorderPlaylistSongAsync(song.Index, song.Index + 1);
    }

    private async Task ReorderPlaylistSongAsync(int from, int to)
    {
        if (_playlistBusy || OpenPersonalPlaylist is not { } playlist) return;
        if (from < 0 || to < 0 || from >= playlist.TrackPaths.Count || to >= playlist.TrackPaths.Count) return;
        var items = playlist.TrackPaths.ToList();
        (items[from], items[to]) = (items[to], items[from]);
        await SaveLocalPlaylistAsync(() => _localPlaylistStore.Update(playlist.Id, playlist.Name, items), _ => { }, "Không sắp xếp được playlist.");
    }

    private async void RemovePlaylistSongClicked(object sender, RoutedEventArgs args)
    {
        if (_playlistBusy || OpenPersonalPlaylist is not { } playlist || sender is not Button { Tag: PlaylistSong song }) return;
        var remaining = playlist.TrackPaths.Where((_, i) => i != song.Index).ToArray();
        await SaveLocalPlaylistAsync(() => _localPlaylistStore.Update(playlist.Id, playlist.Name, remaining), _ => { }, "Không bỏ được bài khỏi playlist.");
    }

    private async Task<string?> PromptPlaylistNameAsync(XamlRoot root, string title, string initial, string primaryText)
    {
        var input = new TextBox { Header = "Tên playlist", Text = initial, MaxLength = LocalPlaylistStore.NameLimit };
        var dialog = new ContentDialog
        {
            Title = title,
            Content = input,
            PrimaryButtonText = primaryText,
            CloseButtonText = "Hủy",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = root,
            RequestedTheme = Shell.RequestedTheme
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return null;
        try
        {
            return LocalPlaylistStore.NormalizeName(input.Text);
        }
        catch (ArgumentException error)
        {
            ReportPlaylist(error.Message, InfoBarSeverity.Warning);
            return null;
        }
    }

    private async Task SaveLocalPlaylistAsync(Func<LocalPlaylist?> mutation, Action<LocalPlaylist> onSaved, string conflictMessage)
    {
        LocalPlaylist? saved = null;
        if (await RunPlaylistChangeAsync(() =>
        {
            saved = mutation();
            return _localPlaylistStore.ReadAll();
        }, lists =>
        {
            _localPlaylists = lists;
            _playlistsLoaded = true;
        }))
        {
            RenderPlaylists();
            if (saved is not null) onSaved(saved);
            else ReportPlaylist(conflictMessage, InfoBarSeverity.Warning);
        }
    }

    private async Task<bool> RunPlaylistChangeAsync<T>(Func<T> work, Action<T> apply)
    {
        if (_playlistBusy || _closing) return false;
        _playlistBusy = true;
        UpdatePlaylistControls();
        try
        {
            T result = await Task.Run(work);
            if (_closing) return false;
            apply(result);
            return true;
        }
        catch (Exception error)
        {
            if (!_closing) ReportPlaylist($"Lỗi playlist: {error.Message}", InfoBarSeverity.Error);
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
        PlaylistNotice.Severity = severity;
        PlaylistNotice.Message = message;
        PlaylistNotice.IsOpen = true;
    }
}
