using Aurelia.App.Drive;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace Aurelia.App;

public sealed partial class MainWindow
{
    private sealed record SearchMatch(string Title, string Kind, object Item);

    private void FocusGlobalSearch(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (NowPlayingSection.Visibility == Visibility.Visible) DismissNowPlaying();
        GlobalSearch.Focus(FocusState.Keyboard);
        args.Handled = true;
    }

    private void GlobalSearchChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
        string key = DriveLibraryFilter.SearchKey(sender.Text);
        if (key.Length == 0)
        {
            sender.ItemsSource = null;
            return;
        }

        var rows = _driveLibrary.Apply(sender.Text);
        var local = _localFolderTracks.Where(track => DriveLibraryFilter.SearchKey(track.RelativePath).Contains(key, StringComparison.Ordinal));
        var cards = _driveLibrary.GroupAlbums(rows).Concat(DriveLibraryFilter.GroupArtists(rows))
            .Where(card => DriveLibraryFilter.SearchKey(card.Title).Contains(key, StringComparison.Ordinal));
        sender.ItemsSource = cards.Take(4).Select(card => new SearchMatch(card.Title, card.Artist is null ? "Album" : "Nghệ sĩ", card))
            .Concat(rows.Take(8).Select(row => new SearchMatch(row.Title, "Drive", row)))
            .Concat(local.Take(5).Select(track => new SearchMatch(track.Name, "Trên máy", track))).ToArray();
    }

    private async void GlobalSearchSubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        if (_busy || _closing) return;
        var match = args.ChosenSuggestion as SearchMatch ?? (sender.ItemsSource as SearchMatch[])?.FirstOrDefault();
        if (match is null) return;

        ShowSection(LibrarySection);
        switch (match.Item)
        {
            case DriveLibraryCard card:
                LibraryTabs.SelectedItem = card.Artist is null ? LibraryAlbums : LibraryArtists;
                DriveSearchBox.Text = "";
                LibraryFilterBox.SelectedIndex = 0;
                DriveFolderFilterBox.SelectedIndex = 0;
                OpenLibraryCard(card);
                break;
            case DriveLibraryEntry entry when !_libraryLoading && _driveCancellation is null:
                LibraryTabs.SelectedItem = LibrarySongs;
                var queue = new DrivePlaybackQueue(_driveLibrary.Tracks.Select(row => row.Track), entry.Track)
                    { AutoAdvance = DriveQueueCheck.IsChecked == true };
                await PlayWithDriveQueueAsync(entry.Track, queue);
                break;
            case LocalFolderTrack track:
                LibraryTabs.SelectedItem = LibraryOnDevice;
                int index = Array.IndexOf(_localFolderTracks, track);
                if (index >= 0) await PlayLocalFolderTrackAsync(new LocalFolderQueue(_localFolderName, _localFolderTracks, index));
                break;
        }
    }

    private void AddFromSourcesClicked(object sender, RoutedEventArgs args)
    {
        SourcesFlyout.Hide();
        ShowDriveSource();
        DriveClicked(sender, args);
    }

    private async void SyncFromSourcesClicked(object sender, RoutedEventArgs args)
    {
        SourcesFlyout.Hide();
        ShowDriveSource();
        await RefreshTrackedFoldersAsync();
    }

    private void CacheFromSourcesClicked(object sender, RoutedEventArgs args)
    {
        SourcesFlyout.Hide();
        ShowDriveSource();
        ManageDriveCacheClicked(sender, args);
    }

    private async void ChooseFolderFromSourcesClicked(object sender, RoutedEventArgs args)
    {
        SourcesFlyout.Hide();
        ShowSection(LibrarySection);
        LibraryTabs.SelectedItem = LibraryOnDevice;
        await LoadLocalFolderAsync(choose: true);
    }

    private void ShowDriveSource()
    {
        ShowSection(LibrarySection);
        if (LibraryTabs.SelectedItem == LibraryOnDevice) LibraryTabs.SelectedItem = LibraryAlbums;
    }
}
