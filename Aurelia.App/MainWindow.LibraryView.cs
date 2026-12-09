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

public sealed partial class MainWindow
{
    private readonly List<DriveTrackId> _recentDriveTracks = [];
    private DriveLibraryCard? _albumPage;
    private DriveLibraryCard? _artistPage;

    private void LibraryTabChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (LibraryCards is null || DriveTracks is null)
        {
            return;
        }
        ClearLibraryDetail();
        ApplyDriveLibraryFilter();
    }

    private void LibrarySortChanged(object sender, SelectionChangedEventArgs args) => ApplyDriveLibraryFilter();

    private void ClearLibraryDetail()
    {
        bool hadAlbum = _albumPage is not null;
        _albumPage = null;
        _artistPage = null;
        if (hadAlbum)
        {
            SelectLibraryAlbum(null);
        }
    }

    private void LibraryCardClicked(object sender, ItemClickEventArgs args)
    {
        if (args.ClickedItem is not DriveLibraryCard card)
        {
            return;
        }
        OpenLibraryCard(card);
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
        if (_albumPage is not null)
        {
            _albumPage = null;
            SelectLibraryAlbum(null);
        }
        else
        {
            _artistPage = null;
        }
        ApplyDriveLibraryFilter();
        LibraryTabs.SelectedItem?.Focus(FocusState.Programmatic);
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
        bool onDevice = LibraryTabs.SelectedItem == LibraryOnDevice;
        bool favorites = LibraryTabs.SelectedItem == LibraryFavorites;
        bool songs = _albumPage is not null || LibraryTabs.SelectedItem == LibrarySongs;
        ListViewBase active = songs ? DriveTracks : LibraryCards;
        ListViewBase inactive = songs ? LibraryCards : DriveTracks;
        if (active.Header is null)
        {
            inactive.Header = null;
            active.Header = LibraryHeader;
        }
        inactive.Visibility = Visibility.Collapsed;
        active.Visibility = onDevice || favorites ? Visibility.Collapsed : Visibility.Visible;
        LocalFolderPanel.Visibility = onDevice ? Visibility.Visible : Visibility.Collapsed;
        FavoritesPanel.Visibility = favorites ? Visibility.Visible : Visibility.Collapsed;
        DriveButton.Visibility = onDevice || favorites ? Visibility.Collapsed : Visibility.Visible;
        ManageDriveLibraryButton.Visibility = DriveButton.Visibility;
        if (favorites) RefreshFavoritesView();

        var detail = _albumPage ?? _artistPage;
        LibraryDetail.Visibility = detail is null ? Visibility.Collapsed : Visibility.Visible;
        LibraryDetailTitle.Text = detail?.Title ?? "";
        LibraryDetailArt.Visibility = _albumPage is null ? Visibility.Collapsed : Visibility.Visible;
        LibraryDetailArt.DataContext = _albumPage;
        AudioFileTags? tags = _albumPage?.Rows[0].Tags;
        LibraryAlbumArtist.Text = tags?.AlbumArtist ?? tags?.Artist ?? "";
        LibraryAlbumArtist.Visibility = LibraryAlbumArtist.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        DriveTrackActions.Visibility = songs && rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        int count = rows.Count;
        if (!songs)
        {
            bool artists = _artistPage is null && LibraryTabs.SelectedItem == LibraryArtists;
            var cards = artists ? DriveLibraryFilter.GroupArtists(rows) : _driveLibrary.GroupAlbums(rows);
            if (LibrarySortBox?.SelectedIndex == 1)
            {
                cards = cards.OrderBy(card => card.Title, StringComparer.CurrentCultureIgnoreCase).ToArray();
            }
            LibraryCards.ItemsSource = cards;
            count = cards.Count;
            LibraryCount.Text = $"{count} {(artists ? "nghệ sĩ" : "album")} · {rows.Count} bài hát";
        }
        else
        {
            LibraryCount.Text = $"{count} bài hát";
        }
        LibraryCount.Visibility = count == 0 ? Visibility.Collapsed : Visibility.Visible;
        EmptyLibrary.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;

        DriveLibraryEntry[] recent = detail is null && LibraryTabs.SelectedItem == LibraryAlbums && LibraryFilterBox.SelectedIndex == 0
            ? _recentDriveTracks.Select(id => rows.FirstOrDefault(row => row.Track.Id == id)).OfType<DriveLibraryEntry>().ToArray()
            : [];
        UpdateRecentShelf(recent);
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
            int columns = Math.Max(2, (int)(width / 166));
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
