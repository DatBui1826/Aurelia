using System.Diagnostics;
using System.Runtime.InteropServices;
using Aurelia.App.Drive;
using Microsoft.Data.Sqlite;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Aurelia.App;

public sealed partial class MainWindow
{
    private readonly ExploreSavedStore _exploreSavedStore = new(Path.Combine(DataDirectory, "library.db"));
    private HashSet<string>? _favorites;
    private bool _savingFavorite;

    private sealed record FavoriteListItem(string Key, string Title, string Subtitle, string SourceBadge,
        LocalFolderTrack? LocalTrack = null, DriveLibraryEntry? DriveEntry = null, string? DirectLocalPath = null);

    private string? FavoriteKey => _visibleLyricsTrack?.Key;

    private async Task LoadFavoritesAsync()
    {
        try
        {
            _favorites = await Task.Run(() => _exploreSavedStore.ReadFavorites().ToHashSet(StringComparer.Ordinal));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SqliteException)
        {
            Debug.WriteLine(error);
        }
        if (!_closing)
        {
            UpdateFavoriteButton();
            SyncAllLocalSongRowFavorites();
            RefreshFavoritesView();
        }
    }

    private void UpdateFavoriteButton()
    {
        string? key = FavoriteKey;
        bool favorite = key is not null && _favorites?.Contains(key) == true;
        bool enabled = !_savingFavorite && key is not null && _favorites is not null;
        string glyph = favorite ? "\uEB52" : "\uEB51";
        var brush = GetThemeBrush(favorite ? "AureliaHeartBrush" : "AureliaMutedBrush");

        PlayerFavorite.IsEnabled = enabled;
        PlayerFavorite.IsChecked = favorite;
        FavoriteIcon.Glyph = glyph;
        FavoriteIcon.Foreground = brush;

        if (MiniFavoriteButton is not null && MiniFavoriteIcon is not null)
        {
            MiniFavoriteButton.IsEnabled = enabled;
            MiniFavoriteButton.IsChecked = favorite;
            MiniFavoriteIcon.Glyph = glyph;
            MiniFavoriteIcon.Foreground = brush;
        }
        SyncTrayPopover();
    }

    private async void FavoriteClicked(object sender, RoutedEventArgs args)
    {
        if (_savingFavorite || FavoriteKey is not { } key || _favorites is not { } favorites) return;
        bool favorite = !favorites.Contains(key);
        await SetFavoriteStateAsync(key, favorite);
    }

    private async Task SetFavoriteStateAsync(string key, bool favorite)
    {
        if (_savingFavorite || _favorites is not { } favorites) return;
        _savingFavorite = true;
        UpdateFavoriteButton();
        try
        {
            await Task.Run(() => _exploreSavedStore.SetFavorite(key, favorite));
            if (favorite) favorites.Add(key);
            else favorites.Remove(key);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SqliteException)
        {
            if (!_closing)
            {
                ErrorNotice.Title = "Không lưu được bài yêu thích";
                ErrorNotice.Message = "Hãy thử bấm nút thích bài hát lần nữa.";
                ErrorNotice.IsOpen = true;
            }
        }
        finally
        {
            _savingFavorite = false;
            if (!_closing)
            {
                UpdateFavoriteButton();
                SyncLocalSongRowFavorite(key, _favorites?.Contains(key) == true);
                RefreshFavoritesView();
            }
        }
    }

    private void RefreshFavoritesView()
    {
        if (FavoritesList is null || FavoritesEmpty is null || FavoritesStatus is null) return;
        if (_favorites is null || _favorites.Count == 0)
        {
            FavoritesList.ItemsSource = Array.Empty<FavoriteListItem>();
            FavoritesEmpty.Visibility = Visibility.Visible;
            FavoritesStatus.Text = "0 bài hát yêu thích";
            if (SidebarFavCount is not null) SidebarFavCount.Text = "0";
            if (SidebarFavBadge is not null) SidebarFavBadge.Visibility = Visibility.Collapsed;
            if (PlayAllFavoritesButton is not null) PlayAllFavoritesButton.IsEnabled = false;
            return;
        }

        var localByKey = _localFolderTracks.ToDictionary(
            track => "local:" + track.Path.ToUpperInvariant(),
            track => track,
            StringComparer.Ordinal);
        var driveByKey = _driveLibrary.Tracks.ToDictionary(
            entry => LyricsTrack.DriveKey(entry.Track.Id.AccountId, entry.Track.Id.FileId),
            entry => entry,
            StringComparer.Ordinal);

        var items = new List<FavoriteListItem>();
        foreach (string key in _favorites)
        {
            if (driveByKey.TryGetValue(key, out var driveEntry))
            {
                items.Add(new FavoriteListItem(key, driveEntry.Title, driveEntry.Credits,
                    string.IsNullOrWhiteSpace(driveEntry.Quality) ? "Drive" : $"Drive · {driveEntry.Quality}",
                    DriveEntry: driveEntry));
            }
            else if (localByKey.TryGetValue(key, out var localTrack))
            {
                items.Add(new FavoriteListItem(key, localTrack.DisplayTitle, localTrack.DisplayCredits,
                    $"Trên máy · {localTrack.DisplayQuality}", LocalTrack: localTrack));
            }
            else if (key.StartsWith("local:", StringComparison.Ordinal))
            {
                string rawPath = key["local:".Length..];
                if (File.Exists(rawPath))
                {
                    items.Add(new FavoriteListItem(key, Path.GetFileNameWithoutExtension(rawPath), rawPath,
                        "Trên máy", DirectLocalPath: rawPath));
                }
            }
        }

        items.Sort((a, b) => StringComparer.CurrentCultureIgnoreCase.Compare(a.Title, b.Title));
        FavoritesList.ItemsSource = items;
        FavoritesEmpty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        FavoritesStatus.Text = $"{items.Count} bài hát yêu thích";
        if (SidebarFavCount is not null) SidebarFavCount.Text = items.Count.ToString();
        if (SidebarFavBadge is not null)
        {
            bool railExpanded = NavFavoritesLabel?.Visibility == Visibility.Visible;
            SidebarFavBadge.Visibility = railExpanded && items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        if (PlayAllFavoritesButton is not null)
        {
            PlayAllFavoritesButton.IsEnabled = items.Any(i => i.LocalTrack is not null || (i.DirectLocalPath is { } p && File.Exists(p)));
        }
    }

    private async void PlayAllFavoritesClicked(object sender, RoutedEventArgs args)
    {
        if (_busy || _closing || FavoritesList.ItemsSource is not IEnumerable<FavoriteListItem> items) return;
        var tracks = items.Select(i => i.LocalTrack ?? (i.DirectLocalPath is { } p && File.Exists(p)
                ? new LocalFolderTrack(p, Path.GetFileName(p)) : null))
            .OfType<LocalFolderTrack>()
            .ToArray();
        if (tracks.Length == 0) return;
        await PlayLocalFolderTrackAsync(new LocalFolderQueue("Đã thích", tracks, 0));
    }

    private async void FavoriteItemClicked(object sender, ItemClickEventArgs args)
    {
        if (_busy || _closing || args.ClickedItem is not FavoriteListItem item) return;
        if (item.DriveEntry is { } driveEntry && !_libraryLoading && _driveCancellation is null)
        {
            var queue = new DrivePlaybackQueue(_driveLibrary.Tracks.Select(row => row.Track), driveEntry.Track)
                { AutoAdvance = DriveQueueCheck.IsChecked == true };
            await PlayWithDriveQueueAsync(driveEntry.Track, queue);
        }
        else if (item.LocalTrack is { } localTrack)
        {
            int index = Array.IndexOf(_localFolderTracks, localTrack);
            if (index >= 0)
            {
                await PlayLocalFolderTrackAsync(new LocalFolderQueue(_localFolderName, _localFolderTracks, index));
            }
        }
        else if (item.DirectLocalPath is { } directPath && File.Exists(directPath))
        {
            _driveNoticeForPlayback = false;
            UpdateNowDriveStatus();
            await RunCommandAsync(() => Task.Run(() => OpenLocalPlayback(directPath)));
        }
    }

    private async void RemoveFavoriteItemClicked(object sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: FavoriteListItem item })
        {
            await SetFavoriteStateAsync(item.Key, false);
        }
    }

    private async void FavoriteCoverChanged(FrameworkElement sender, DataContextChangedEventArgs args)
    {
        if (sender is not Image image) return;
        image.Source = null;
        if (args.NewValue is not FavoriteListItem item) return;
        try
        {
            byte[]? bytes = null;
            if (item.DriveEntry is { } driveEntry)
            {
                bytes = await Task.Run(() => ReadLibraryCover(new DriveLibraryCard(driveEntry.Title, driveEntry.Credits, [driveEntry])));
            }
            else if ((item.LocalTrack?.Path ?? item.DirectLocalPath) is { } path && File.Exists(path))
            {
                if (TryGetCachedCover(path, 128, out var cached))
                {
                    image.Source = cached;
                    return;
                }
                bytes = await Task.Run(() =>
                {
                    using var file = TagLib.File.Create(path, TagLib.ReadStyle.None);
                    return ReadCoverBytes(file.Tag);
                });
                if (_closing) return;
                if (bytes is null)
                {
                    PutCachedCover(path, 128, null);
                    return;
                }
                var localBitmap = await DecodeCoverAsync(bytes, 128);
                if (_closing) return;
                PutCachedCover(path, 128, localBitmap);
                if (ReferenceEquals(image.DataContext, item)) image.Source = localBitmap;
                return;
            }
            if (bytes is null || _closing || !ReferenceEquals(image.DataContext, item)) return;
            var bitmap = await DecodeCoverAsync(bytes, 128);
            if (!_closing && ReferenceEquals(image.DataContext, item))
            {
                image.Source = bitmap;
            }
        }
        catch (Exception error) when (AudioFileTags.IsReadError(error) || error is COMException)
        {
            Debug.WriteLine(error);
        }
    }
}
