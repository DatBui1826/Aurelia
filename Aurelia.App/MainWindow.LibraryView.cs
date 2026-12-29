using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Aurelia.App.Drive;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;
using Windows.System;

namespace Aurelia.App;

internal sealed class LocalSongRow : INotifyPropertyChanged
{
    private bool _isFavorite;
    private bool _isPlaying;
    private Brush _favoriteBrush;
    private Brush _titleBrush;
    private Brush _numberBrush;

    public LocalSongRow(LocalFolderTrack track, int index, bool isFavorite, bool isPlaying,
        Brush heartBrush, Brush mutedBrush, Brush accentBrush, Brush textBrush)
    {
        Track = track;
        RowNumber = (index + 1).ToString("D2");
        _isFavorite = isFavorite;
        _isPlaying = isPlaying;
        _favoriteBrush = isFavorite ? heartBrush : mutedBrush;
        _titleBrush = isPlaying ? accentBrush : textBrush;
        _numberBrush = isPlaying ? accentBrush : mutedBrush;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public LocalFolderTrack Track { get; }
    public string RowNumber { get; }
    public string RowDisplay => _isPlaying ? "▶" : RowNumber;
    public string Path => Track.Path;
    public string RelativePath => Track.RelativePath;
    public string DisplayTitle => Track.DisplayTitle;
    public string DisplayCredits => Track.DisplayCredits;
    public string DisplayQuality => Track.DisplayQuality;
    public string DisplayDuration => Track.DisplayDuration;
    public string FavoriteGlyph => _isFavorite ? "\uEB52" : "\uEB51";
    public Brush FavoriteBrush => _favoriteBrush;
    public Brush TitleBrush => _titleBrush;
    public Brush NumberBrush => _numberBrush;
    public string FavoriteTooltip => _isFavorite ? "Bỏ khỏi Đã thích" : "Thích bài hát";

    public void SetFavorite(bool isFavorite, Brush heartBrush, Brush mutedBrush)
    {
        var nextBrush = isFavorite ? heartBrush : mutedBrush;
        if (_isFavorite == isFavorite && ReferenceEquals(_favoriteBrush, nextBrush)) return;
        _isFavorite = isFavorite;
        _favoriteBrush = nextBrush;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FavoriteGlyph)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FavoriteBrush)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FavoriteTooltip)));
    }

    public void SetPlaying(bool isPlaying, Brush accentBrush, Brush textBrush, Brush mutedBrush)
    {
        var nextTitle = isPlaying ? accentBrush : textBrush;
        var nextNumber = isPlaying ? accentBrush : mutedBrush;
        if (_isPlaying == isPlaying && ReferenceEquals(_titleBrush, nextTitle)) return;
        _isPlaying = isPlaying;
        _titleBrush = nextTitle;
        _numberBrush = nextNumber;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RowDisplay)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TitleBrush)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(NumberBrush)));
    }
}

public sealed partial class MainWindow
{
    private readonly List<DriveTrackId> _recentDriveTracks = [];
    private readonly List<string> _recentLocalPaths = [];
    private DriveLibraryCard? _albumPage;
    private DriveLibraryCard? _artistPage;
    private LocalLibraryCard? _localAlbumPage;
    private LocalLibraryCard? _localArtistPage;
    private bool _updatingSubfolderFilter;

    private sealed record LocalSubfolderOption(string? SubfolderKey, string Label);

    private void RefreshLocalSubfolderFilter()
    {
        if (LibraryFilterBox is null) return;
        string? previousKey = (LibraryFilterBox.SelectedItem as LocalSubfolderOption)?.SubfolderKey;
        string[] subfolders = LocalLibraryFilter.ListSubfolders(_localFolderTracks);
        bool hasRootFiles = subfolders.Length > 0 && _localFolderTracks.Any(t => LocalLibraryFilter.SubfolderOf(t).Length == 0);

        var options = new List<LocalSubfolderOption> { new(null, "Tất cả thư mục") };
        foreach (string folder in subfolders)
        {
            options.Add(new(folder, folder));
        }
        if (hasRootFiles)
        {
            options.Add(new("", "Thư mục gốc"));
        }

        _updatingSubfolderFilter = true;
        try
        {
            LibraryFilterBox.ItemsSource = options;
            var match = previousKey is not null
                ? options.FirstOrDefault(o => string.Equals(o.SubfolderKey, previousKey, StringComparison.OrdinalIgnoreCase))
                : null;
            LibraryFilterBox.SelectedItem = match ?? options[0];
        }
        finally
        {
            _updatingSubfolderFilter = false;
        }
        RebuildSubfolderPills(options);
    }

    private void RebuildSubfolderPills(IReadOnlyList<LocalSubfolderOption> options)
    {
        if (SubfolderPillsPanel is null || SubfolderPillsBorder is null) return;
        SubfolderPillsPanel.Children.Clear();
        if (options.Count <= 1)
        {
            SubfolderPillsBorder.Visibility = Visibility.Collapsed;
            return;
        }

        foreach (var opt in options)
        {
            string label = opt.SubfolderKey is null ? "Tất cả" : opt.Label;
            var pill = new Button
            {
                Content = label,
                Tag = opt,
                Height = 26,
                Padding = new Thickness(10, 0, 10, 0),
                CornerRadius = new CornerRadius(7),
                FontSize = 12,
                BorderThickness = new Thickness(0)
            };
            pill.Click += (_, _) =>
            {
                if (LibraryFilterBox is not null) LibraryFilterBox.SelectedItem = opt;
                UpdateSubfolderPillStyles();
            };
            SubfolderPillsPanel.Children.Add(pill);
        }
        UpdateSubfolderPillStyles();
        SubfolderPillsBorder.Visibility = Shell.ActualWidth >= 860 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateSubfolderPillStyles()
    {
        if (SubfolderPillsPanel is null) return;
        string? selectedKey = (LibraryFilterBox?.SelectedItem as LocalSubfolderOption)?.SubfolderKey;
        var activeBg = GetThemeBrush("AureliaAccentBrush");
        var activeFg = GetThemeBrush("AureliaOnAccentBrush");
        var idleBg = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        var idleFg = GetThemeBrush("AureliaMutedBrush");

        foreach (Button pill in SubfolderPillsPanel.Children.OfType<Button>())
        {
            bool active = pill.Tag is LocalSubfolderOption opt &&
                string.Equals(opt.SubfolderKey, selectedKey, StringComparison.OrdinalIgnoreCase);
            pill.Background = active ? activeBg : idleBg;
            pill.Foreground = active ? activeFg : idleFg;
            pill.FontWeight = active ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
        }
    }

    private void LibraryViewPillClicked(object sender, RoutedEventArgs args)
    {
        if (sender is not Button { Tag: string tag } || LibraryTabs is null) return;
        LibraryTabs.SelectedItem = tag switch
        {
            "artists" => LibraryArtists,
            "songs" => LibrarySongs,
            "favorites" => LibraryFavorites,
            _ => LibraryAlbums
        };
    }

    private void UpdateLibraryViewPillStyles()
    {
        if (TabAlbumsPill is null || LibraryTabs is null) return;
        var activeBg = GetThemeBrush("AureliaTextBrush");
        var activeFg = GetThemeBrush("AureliaOnAccentBrush");
        var idleBg = GetThemeBrush("AureliaSurfaceBrush");
        var idleFg = GetThemeBrush("AureliaTextBrush");
        var idleBorder = GetThemeBrush("AureliaBorderBrush");

        (Button Pill, SelectorBarItem Tab)[] pairs =
        [
            (TabAlbumsPill, LibraryAlbums),
            (TabArtistsPill, LibraryArtists),
            (TabSongsPill, LibrarySongs),
            (TabFavoritesPill, LibraryFavorites)
        ];
        foreach (var (pill, tab) in pairs)
        {
            bool active = ReferenceEquals(LibraryTabs.SelectedItem, tab);
            pill.Background = active ? activeBg : idleBg;
            pill.Foreground = active ? activeFg : idleFg;
            pill.BorderBrush = active ? activeBg : idleBorder;
            pill.BorderThickness = new Thickness(1);
            pill.FontWeight = active ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
        }
    }

    private async void ShufflePlayLibraryClicked(object sender, RoutedEventArgs args)
    {
        if (_busy || _closing || _localFolderTracks.Length == 0) return;
        var shuffled = _localFolderTracks.ToArray();
        Random.Shared.Shuffle(shuffled);
        _shufflePlayback = true;
        await PlayLocalFolderTrackAsync(new LocalFolderQueue(_localFolderName, shuffled, 0));
    }

    private void SyncAllLocalSongRowFavorites()
    {
        if (LocalFolderFiles?.ItemsSource is not LocalSongRow[] rows) return;
        var heartBrush = GetThemeBrush("AureliaHeartBrush");
        var mutedBrush = GetThemeBrush("AureliaMutedBrush");
        foreach (var row in rows)
        {
            string key = "local:" + row.Path.ToUpperInvariant();
            row.SetFavorite(_favorites?.Contains(key) == true, heartBrush, mutedBrush);
        }
    }

    private void SyncLocalSongRowFavorite(string key, bool liked)
    {
        if (LocalFolderFiles?.ItemsSource is not LocalSongRow[] rows) return;
        if (!key.StartsWith("local:", StringComparison.Ordinal)) return;
        string targetPath = key["local:".Length..];
        var heartBrush = GetThemeBrush("AureliaHeartBrush");
        var mutedBrush = GetThemeBrush("AureliaMutedBrush");
        foreach (var row in rows)
        {
            if (string.Equals(row.Path, targetPath, StringComparison.OrdinalIgnoreCase))
            {
                row.SetFavorite(liked, heartBrush, mutedBrush);
            }
        }
    }

    private void SyncActiveLocalSongRow(string? activePath)
    {
        if (LocalFolderFiles?.ItemsSource is not LocalSongRow[] rows) return;
        var accentBrush = GetThemeBrush("AureliaAccentBrush");
        var textBrush = GetThemeBrush("AureliaTextBrush");
        var mutedBrush = GetThemeBrush("AureliaMutedBrush");
        foreach (var row in rows)
        {
            bool playing = activePath is not null &&
                string.Equals(row.Path, activePath, StringComparison.OrdinalIgnoreCase);
            row.SetPlaying(playing, accentBrush, textBrush, mutedBrush);
        }
    }

    private void LibraryTabChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (LibraryCards is null || LocalFolderFiles is null)
        {
            return;
        }
        ClearLibraryDetail();
        UpdateLibraryViewPillStyles();
        UpdateActiveNavSection(LibrarySection);
        RenderUnifiedLibrary();
    }

    private void LibrarySortChanged(object sender, SelectionChangedEventArgs args) => RenderUnifiedLibrary();

    private void ClearLibraryDetail()
    {
        bool hadAlbum = _albumPage is not null;
        _albumPage = null;
        _artistPage = null;
        _localAlbumPage = null;
        _localArtistPage = null;
        if (hadAlbum)
        {
            SelectLibraryAlbum(null);
        }
    }

    private void LibraryCardClicked(object sender, ItemClickEventArgs args)
    {
        if (args.ClickedItem is LocalLibraryCard localCard)
        {
            OpenLocalLibraryCard(localCard);
            return;
        }
        if (args.ClickedItem is DriveLibraryCard card)
        {
            OpenLibraryCard(card);
        }
    }

    private void OpenLocalLibraryCard(LocalLibraryCard card)
    {
        if (card.ArtistKey is not null)
        {
            _localArtistPage = card;
            _localAlbumPage = null;
        }
        else
        {
            _localAlbumPage = card;
        }
        RenderUnifiedLibrary();
        LibraryDetail.StartBringIntoView();
    }

    private void OpenLibraryCard(DriveLibraryCard card)
    {
        if (card.Artist is not null)
        {
            _artistPage = card;
        }
        else
        {
            _albumPage = card;
            SelectLibraryAlbum(card.Album);
        }
        ApplyDriveLibraryFilter(selectFirst: true);
        LibraryDetail.StartBringIntoView();
    }

    private void LibraryBackClicked(object sender, RoutedEventArgs args)
    {
        if (_localAlbumPage is not null)
        {
            _localAlbumPage = null;
        }
        else if (_localArtistPage is not null)
        {
            _localArtistPage = null;
        }
        else if (_albumPage is not null)
        {
            _albumPage = null;
            SelectLibraryAlbum(null);
        }
        else
        {
            _artistPage = null;
        }
        RenderUnifiedLibrary();
        LibraryTabs.SelectedItem?.Focus(FocusState.Programmatic);
    }

    private void RememberLocalTrack(string path)
    {
        _recentLocalPaths.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        _recentLocalPaths.Insert(0, path);
        if (_recentLocalPaths.Count > 8)
        {
            _recentLocalPaths.RemoveAt(8);
        }
        RenderUnifiedLibrary();
    }

    private void RenderUnifiedLibrary()
    {
        if (_closing || LibraryCards is null || LocalFolderFiles is null || FavoritesPanel is null || LibraryTabs is null)
        {
            return;
        }

        bool favorites = LibraryTabs.SelectedItem == LibraryFavorites;
        bool songsTab = LibraryTabs.SelectedItem == LibrarySongs;
        bool showSongs = _localAlbumPage is not null || songsTab;
        bool artists = !favorites && !showSongs && _localArtistPage is null && LibraryTabs.SelectedItem == LibraryArtists;

        LocalLibrarySort sort = (LibrarySortBox?.SelectedIndex ?? 0) switch
        {
            1 => LocalLibrarySort.NameAsc,
            2 => LocalLibrarySort.ModifiedNewest,
            3 => LocalLibrarySort.ModifiedOldest,
            4 => LocalLibrarySort.QualityDesc,
            _ => LocalLibrarySort.Recent
        };
        string? selectedSubfolder = (LibraryFilterBox?.SelectedItem as LocalSubfolderOption)?.SubfolderKey;
        string query = DriveSearchBox?.Text ?? "";
        UpdateSubfolderPillStyles();
        UpdateLibraryViewPillStyles();

        var rows = LocalLibraryFilter.Apply(
            _localFolderTracks,
            query: query,
            sort: sort,
            recentPaths: _recentLocalPaths,
            albumKey: _localAlbumPage?.AlbumKey,
            artistKey: _localAlbumPage is null ? _localArtistPage?.ArtistKey : null,
            subfolder: selectedSubfolder);

        var detail = _localAlbumPage ?? _localArtistPage;
        LibraryHeroBanner.Visibility = !favorites && detail is null && string.IsNullOrWhiteSpace(query)
            ? Visibility.Visible : Visibility.Collapsed;
        if (ShufflePlayLibraryButton is not null) ShufflePlayLibraryButton.IsEnabled = _localFolderTracks.Length > 0;

        DriveTracks.Visibility = Visibility.Collapsed;
        FavoritesPanel.Visibility = favorites ? Visibility.Visible : Visibility.Collapsed;
        LibraryCards.Visibility = !favorites && !showSongs && !artists ? Visibility.Visible : Visibility.Collapsed;
        ArtistCards.Visibility = artists ? Visibility.Visible : Visibility.Collapsed;
        LocalFolderFiles.Visibility = !favorites && showSongs ? Visibility.Visible : Visibility.Collapsed;
        LibraryHeader.Visibility = favorites ? Visibility.Collapsed : Visibility.Visible;
        if (DriveSearchBox is not null) DriveSearchBox.IsEnabled = _localFolderTracks.Length > 0;
        if (favorites)
        {
            LibraryCount.Text = $"{_favorites?.Count ?? 0} bài đã thích";
            LibraryCount.Visibility = Visibility.Visible;
            RefreshFavoritesView();
            return;
        }

        LibraryDetail.Visibility = detail is null ? Visibility.Collapsed : Visibility.Visible;
        LibraryDetailTitle.Text = detail?.Title ?? "";
        LibraryDetailArt.Visibility = _localAlbumPage is null ? Visibility.Collapsed : Visibility.Visible;
        LibraryDetailArt.DataContext = _localAlbumPage;
        LibraryAlbumArtist.Text = _localAlbumPage?.CoverTrack?.AlbumArtist ?? _localAlbumPage?.CoverTrack?.Artist ?? "";
        LibraryAlbumArtist.Visibility = LibraryAlbumArtist.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

        int count;
        if (!showSongs)
        {
            var cards = artists ? LocalLibraryFilter.GroupArtists(rows, sort) : LocalLibraryFilter.GroupAlbums(rows, sort);
            if (artists) ArtistCards.ItemsSource = cards;
            else LibraryCards.ItemsSource = cards;
            count = cards.Length;
            LibraryCount.Text = $"{count} {(artists ? "nghệ sĩ" : "album")} · {rows.Length} bài hát";
        }
        else
        {
            var heartBrush = GetThemeBrush("AureliaHeartBrush");
            var mutedBrush = GetThemeBrush("AureliaMutedBrush");
            var accentBrush = GetThemeBrush("AureliaAccentBrush");
            var textBrush = GetThemeBrush("AureliaTextBrush");
            string? activePath = _openedLyricsTrack?.AudioPath;
            var songRows = rows.Select((track, i) =>
            {
                bool liked = _favorites?.Contains("local:" + track.Path.ToUpperInvariant()) == true;
                bool playing = activePath is not null && string.Equals(track.Path, activePath, StringComparison.OrdinalIgnoreCase);
                return new LocalSongRow(track, i, liked, playing, heartBrush, mutedBrush, accentBrush, textBrush);
            }).ToArray();
            LocalFolderFiles.ItemsSource = songRows;
            if (_openedLyricsTrack is { } activeLocal)
            {
                var activeRow = songRows.FirstOrDefault(r => string.Equals(r.Path, activeLocal.AudioPath, StringComparison.OrdinalIgnoreCase));
                if (activeRow is not null) LocalFolderFiles.SelectedItem = activeRow;
            }
            count = songRows.Length;
            LibraryCount.Text = $"{count} bài hát";
        }

        LibraryCount.Visibility = count == 0 ? Visibility.Collapsed : Visibility.Visible;
        EmptyLibrary.Text = _localFolderPath is null
            ? "Chọn thư mục nhạc trên máy hoặc bấm Tải từ Drive để bắt đầu nghe."
            : _localFolderTracks.Length == 0
                ? "Thư mục hiện tại chưa có file nhạc hỗ trợ (FLAC, WAV, ALAC, AIFF, MP3)."
                : "Không có bài hát nào khớp bộ lọc hiện tại.";
        EmptyLibrary.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;

        var recent = detail is null && LibraryTabs.SelectedItem == LibraryAlbums && selectedSubfolder is null && string.IsNullOrWhiteSpace(query)
            ? _recentLocalPaths
                .Select(p => _localFolderTracks.FirstOrDefault(t => string.Equals(t.Path, p, StringComparison.OrdinalIgnoreCase)))
                .OfType<LocalFolderTrack>()
                .ToArray()
            : [];
        UpdateLocalRecentShelf(recent);
    }

    private void UpdateLocalRecentShelf(LocalFolderTrack[] recent)
    {
        var children = LibraryRecentTracks.Children;
        if (children.OfType<Button>().Select(b => b.Tag).SequenceEqual(recent)) return;

        children.Clear();
        foreach (var track in recent)
        {
            var coverBorder = new Border
            {
                Width = 36, Height = 36, CornerRadius = new CornerRadius(7),
                Background = GetThemeBrush("AureliaRailBrush")
            };
            var coverGrid = new Grid();
            coverGrid.Children.Add(new SymbolIcon(Symbol.Audio) { Foreground = GetThemeBrush("AureliaMutedBrush") });
            var coverImage = new Image { Stretch = Stretch.UniformToFill, DataContext = track };
            coverImage.DataContextChanged += LocalCoverChanged;
            LocalCoverChanged(coverImage, null!);
            coverGrid.Children.Add(coverImage);
            coverBorder.Child = coverGrid;

            var titleText = new TextBlock { Text = track.DisplayTitle, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
            var subText = new TextBlock { Text = track.DisplayCredits, FontSize = 11, Foreground = GetThemeBrush("AureliaMutedBrush"), TextTrimming = TextTrimming.CharacterEllipsis };
            var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1 };
            textStack.Children.Add(titleText);
            textStack.Children.Add(subText);

            var layout = new Grid { ColumnSpacing = 9 };
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(textStack, 1);
            layout.Children.Add(coverBorder);
            layout.Children.Add(textStack);

            var button = new Button
            {
                Width = 216, MinHeight = 52, Padding = new Thickness(7),
                CornerRadius = new CornerRadius(11),
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Background = GetThemeBrush("AureliaSurfaceBrush"),
                BorderBrush = GetThemeBrush("AureliaBorderBrush"),
                BorderThickness = new Thickness(1),
                Tag = track,
                Content = layout
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, track.Label);
            button.Click += async (_, _) =>
            {
                int index = Array.IndexOf(_localFolderTracks, track);
                if (index >= 0) await PlayLocalFolderTrackAsync(new LocalFolderQueue(_localFolderName, _localFolderTracks, index));
            };
            children.Add(button);
        }
        LibraryRecent.Visibility = recent.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SelectLibraryAlbum(DriveAlbumId? id)
    {
        _applyingDriveFilter = true;
        try
        {
            DriveAlbumFilterBox.SelectedItem = DriveAlbumFilterBox.Items.OfType<DriveAlbum>().FirstOrDefault(album => album.Id == id);
        }
        finally
        {
            _applyingDriveFilter = false;
        }
    }

    private IReadOnlyList<DriveLibraryEntry> OrderLibraryRows(IReadOnlyList<DriveLibraryEntry> rows, bool albumDetail) =>
        LibrarySortBox?.SelectedIndex switch
        {
            1 => rows.OrderBy(row => row.Title, StringComparer.CurrentCultureIgnoreCase).ToArray(),
            2 => rows.OrderByDescending(row => row.Format?.Bits ?? 0)
                .ThenByDescending(row => row.Format?.Rate ?? 0)
                .ThenBy(row => row.Title, StringComparer.CurrentCultureIgnoreCase).ToArray(),
            _ when !albumDetail && _recentDriveTracks.Count > 0 => rows.OrderBy(row =>
            {
                int index = _recentDriveTracks.IndexOf(row.Track.Id);
                return index < 0 ? int.MaxValue : index;
            }).ToArray(),
            _ => rows
        };

    private void RenderLibrary(IReadOnlyList<DriveLibraryEntry> rows)
    {
        RenderUnifiedLibrary();
    }

    private void UpdateRecentShelf(DriveLibraryEntry[] recent)
    {
        var children = LibraryRecentTracks.Children;
        if (children.OfType<Button>().Select(button => button.Tag).SequenceEqual(recent)) return;

        for (int index = 0; index < recent.Length; index++)
        {
            var row = recent[index];
            var button = children.OfType<Button>().FirstOrDefault(item => item.Tag is DriveLibraryEntry previous && previous.Track.Id == row.Track.Id);
            if (button is null)
            {
                var coverBorder = new Border
                {
                    Width = 36, Height = 36, CornerRadius = new CornerRadius(7),
                    Background = GetThemeBrush("AureliaRailBrush")
                };
                var coverGrid = new Grid();
                coverGrid.Children.Add(new SymbolIcon(Symbol.Audio) { Foreground = GetThemeBrush("AureliaMutedBrush") });
                var coverImage = new Image { Stretch = Stretch.UniformToFill };
                coverImage.DataContextChanged += LibraryCoverChanged;
                coverGrid.Children.Add(coverImage);
                coverBorder.Child = coverGrid;

                var titleText = new TextBlock { FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
                var subText = new TextBlock { FontSize = 11, Foreground = GetThemeBrush("AureliaMutedBrush"), TextTrimming = TextTrimming.CharacterEllipsis };
                var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1 };
                textStack.Children.Add(titleText);
                textStack.Children.Add(subText);

                var layout = new Grid { ColumnSpacing = 9 };
                layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                Grid.SetColumn(textStack, 1);
                layout.Children.Add(coverBorder);
                layout.Children.Add(textStack);

                button = new Button
                {
                    Width = 216, MinHeight = 52, Padding = new Thickness(7),
                    CornerRadius = new CornerRadius(11),
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Background = GetThemeBrush("AureliaSurfaceBrush"),
                    BorderBrush = GetThemeBrush("AureliaBorderBrush"),
                    BorderThickness = new Thickness(1),
                    Content = layout
                };
                button.Click += LibraryRecentClicked;
            }
            button.Tag = row;
            if (button.Content is Grid cardGrid)
            {
                if (cardGrid.Children[0] is Border cb && cb.Child is Grid cg && cg.Children[1] is Image img)
                {
                    img.DataContext = new DriveLibraryCard(row.Title, row.Credits, [row]);
                }
                if (cardGrid.Children[1] is StackPanel sp && sp.Children[0] is TextBlock tbTitle && sp.Children[1] is TextBlock tbSub)
                {
                    tbTitle.Text = row.Title;
                    tbSub.Text = string.IsNullOrWhiteSpace(row.Credits) ? row.Quality : row.Credits;
                }
            }
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, row.Label);
            int previousIndex = children.IndexOf(button);
            if (previousIndex != index)
            {
                if (previousIndex >= 0) children.RemoveAt(previousIndex);
                children.Insert(index, button);
            }
        }
        while (children.Count > recent.Length) children.RemoveAt(children.Count - 1);
        LibraryRecent.Visibility = recent.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private (Button? Button, FocusState Focus, double Offset) CaptureRecentShelf()
    {
        var focused = Shell.XamlRoot is { } root ? FocusManager.GetFocusedElement(root) as Button : null;
        return (focused is not null && LibraryRecentTracks.Children.Contains(focused) ? focused : null,
            focused?.FocusState ?? FocusState.Unfocused, LibraryRecentScroll.HorizontalOffset);
    }

    private void RestoreRecentShelf((Button? Button, FocusState Focus, double Offset) state)
    {
        if (LibraryRecent.Visibility == Visibility.Visible && (state.Button is not null || state.Offset > 0))
        {
            LibraryRecentScroll.UpdateLayout();
            if (state.Button is { FocusState: FocusState.Unfocused } focused && LibraryRecentTracks.Children.Contains(focused))
            {
                focused.Focus(state.Focus);
            }
            if (LibraryRecentScroll.HorizontalOffset != state.Offset)
            {
                LibraryRecentScroll.ChangeView(state.Offset, null, null, disableAnimation: true);
            }
        }
    }

    private void RememberLibraryTrack(DriveTrackId id)
    {
        _recentDriveTracks.Remove(id);
        _recentDriveTracks.Insert(0, id);
        if (_recentDriveTracks.Count > 8)
        {
            _recentDriveTracks.RemoveAt(8);
        }
        ApplyDriveLibraryFilter(id);
    }

    private void RecentShelfClicked(object sender, RoutedEventArgs args)
    {
        if (sender is not Button { Tag: string direction }) return;
        double step = Math.Max(120, LibraryRecentScroll.ViewportWidth * 0.8);
        double target = LibraryRecentScroll.HorizontalOffset + (direction == "-1" ? -step : step);
        LibraryRecentScroll.ChangeView(Math.Clamp(target, 0, LibraryRecentScroll.ScrollableWidth), null, null,
            disableAnimation: !_nowUiSettings.AnimationsEnabled);
    }

    private async void LibraryRecentClicked(object sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: DriveLibraryEntry row } && DriveTracks.Items.Contains(row) && PlayDriveButton.IsEnabled)
        {
            DriveTracks.SelectedItem = row;
            await PlaySelectedDriveAsync(allowQueue: false);
        }
    }

    private async void LibraryTrackDoubleTapped(object sender, DoubleTappedRoutedEventArgs args)
    {
        if (TrackFromLibraryEvent(args.OriginalSource) is { } row)
        {
            DriveTracks.SelectedItem = row;
            await PlaySelectedDriveAsync();
        }
    }

    private async void LibraryTrackKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key == VirtualKey.Enter && TrackFromLibraryEvent(args.OriginalSource) is { } row)
        {
            args.Handled = true;
            DriveTracks.SelectedItem = row;
            await PlaySelectedDriveAsync();
        }
    }

    private DriveLibraryEntry? TrackFromLibraryEvent(object source)
    {
        for (var element = source as DependencyObject; element is not null && element != DriveTracks;
             element = VisualTreeHelper.GetParent(element))
        {
            if (element is ListViewItem { Content: DriveLibraryEntry row })
            {
                return row;
            }
        }
        return null;
    }

    private void LibraryCardsSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (LibraryCards.ItemsPanelRoot is ItemsWrapGrid panel)
        {
            double width = Math.Max(0, args.NewSize.Width - LibraryCards.Padding.Left - LibraryCards.Padding.Right - 8);
            int columns = Math.Max(2, (int)(width / 172));
            panel.ItemWidth = Math.Floor(width / columns);
        }
    }

    private void ArtistCardsSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (ArtistCards.ItemsPanelRoot is ItemsWrapGrid panel)
        {
            double width = Math.Max(0, args.NewSize.Width - ArtistCards.Padding.Left - ArtistCards.Padding.Right - 8);
            int columns = Math.Max(2, (int)(width / 158));
            panel.ItemWidth = Math.Floor(width / columns);
        }
    }

    private async void LibraryCoverChanged(FrameworkElement sender, DataContextChangedEventArgs args)
    {
        if (sender is not Image image)
        {
            return;
        }
        image.Source = null;
        if (args.NewValue is not DriveLibraryCard card)
        {
            return;
        }
        try
        {
            var bytes = await Task.Run(() => ReadLibraryCover(card));
            if (bytes is null || _closing || !ReferenceEquals(image.DataContext, card))
            {
                return;
            }
            var bitmap = await DecodeCoverAsync(bytes, 320);
            if (!_closing && ReferenceEquals(image.DataContext, card))
            {
                image.Source = bitmap;
            }
        }
        catch (Exception error) when (AudioFileTags.IsReadError(error) || error is COMException)
        {
            Debug.WriteLine(error);
        }
    }

    private byte[]? ReadLibraryCover(DriveLibraryCard card)
    {
        int opened = 0;
        foreach (var row in card.Rows)
        {
            using var cached = _cache.TryOpenMetadata(row.Track);
            if (cached is null)
            {
                continue;
            }
            using var file = TagLib.File.Create(new CoverFile(cached), TagLib.ReadStyle.None);
            if (ReadCoverBytes(file.Tag) is { } bytes)
            {
                return bytes;
            }
            if (++opened == 3)
            {
                break;
            }
        }
        return null;
    }

    private static byte[]? ReadCoverBytes(TagLib.Tag tag)
    {
        var pictures = tag.Pictures;
        var picture = pictures.FirstOrDefault(p => p.Type == TagLib.PictureType.FrontCover) ?? pictures.FirstOrDefault();
        return picture?.Data.Count is > 0 and <= 4 * 1024 * 1024 ? picture.Data.Data : null;
    }

    private static async Task<BitmapImage> DecodeCoverAsync(byte[] bytes, int width)
    {
        using var stream = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(stream))
        {
            writer.WriteBytes(bytes);
            await writer.StoreAsync();
            writer.DetachStream();
        }
        stream.Seek(0);
        var bitmap = new BitmapImage { DecodePixelWidth = width };
        await bitmap.SetSourceAsync(stream);
        return bitmap;
    }

    private sealed class CoverFile(FileStream stream) : TagLib.File.IFileAbstraction
    {
        public string Name => stream.Name;
        public Stream ReadStream => stream;
        public Stream WriteStream => throw new NotSupportedException();
        public void CloseStream(Stream _) { }
    }
}
