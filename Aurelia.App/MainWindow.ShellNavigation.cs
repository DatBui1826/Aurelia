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

        var local = _localFolderTracks.Where(track =>
            DriveLibraryFilter.SearchKey($"{track.DisplayTitle} {track.Artist} {track.Album} {track.RelativePath}").Contains(key, StringComparison.Ordinal)).ToArray();
        var cards = LocalLibraryFilter.GroupAlbums(local).Concat(LocalLibraryFilter.GroupArtists(local))
            .Where(card => DriveLibraryFilter.SearchKey(card.Title).Contains(key, StringComparison.Ordinal));
        sender.ItemsSource = cards.Take(4).Select(card => new SearchMatch(card.Title, card.ArtistKey is null ? "Album" : "Nghệ sĩ", card))
            .Concat(local.Take(10).Select(track => new SearchMatch(track.DisplayTitle, track.DisplayQuality, track))).ToArray();
    }

    private async void GlobalSearchSubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        if (_busy || _closing) return;
        var match = args.ChosenSuggestion as SearchMatch ?? (sender.ItemsSource as SearchMatch[])?.FirstOrDefault();
        if (match is null) return;

        ShowSection(LibrarySection);
        switch (match.Item)
        {
            case LocalLibraryCard card:
                LibraryTabs.SelectedItem = card.ArtistKey is null ? LibraryAlbums : LibraryArtists;
                DriveSearchBox.Text = "";
                LibraryFilterBox.SelectedIndex = 0;
                OpenLocalLibraryCard(card);
                break;
            case LocalFolderTrack track:
                LibraryTabs.SelectedItem = LibrarySongs;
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
        await LoadLocalFolderAsync(choose: true);
    }

    private void ShowDriveSource()
    {
        ShowSection(LibrarySection);
    }
}
