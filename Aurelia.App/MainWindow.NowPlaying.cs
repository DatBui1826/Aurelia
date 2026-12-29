using System.Diagnostics;
using System.Runtime.InteropServices;
using Aurelia.App.Drive;
using Aurelia.Audio;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.UI.ViewManagement;

namespace Aurelia.App;

public sealed partial class MainWindow
{
    private readonly UISettings _nowUiSettings = new();
    private FrameworkElement? _nowReturnSection;
    private Button? _nowEntryButton;
    private LyricsTrack? _nowIdentityTrack;
    private LyricsTrack? _nowArtworkRequested;
    private object? _nowShownQueue;
    private int _nowShownQueueCount = -1;
    private bool _nowFollowQueued;
    private bool _driveNoticeForPlayback;
    private bool _showSideLyrics;
    private bool LyricsPaneVisible => SideLyrics.Visibility == Visibility.Visible ||
        (NowPlayingSection.Visibility == Visibility.Visible && NowTabs.SelectedItem == NowLyricsTab);

    private void OpenPlayerLyricsClicked(object sender, RoutedEventArgs args) => OpenPlayerInformation(sender, NowLyricsTab);
    private void OpenPlayerQueueClicked(object sender, RoutedEventArgs args)
    {
        CompactPlayerFlyout.Hide();
        if (Shell.ActualWidth >= 780)
        {
            ToggleRightQueuePaneClicked(sender, args);
        }
        else
        {
            OpenPlayerInformation(sender, NowQueueTab);
        }
    }

    private bool CanShowSideLyrics => Shell.ActualWidth > 660 && SectionContent.Visibility == Visibility.Visible &&
        LibrarySection.Visibility == Visibility.Visible;

    private void ToggleSideLyricsClicked(object sender, RoutedEventArgs args)
    {
        if (!CanShowSideLyrics)
        {
            OpenPlayerLyricsClicked(sender, args);
            return;
        }
        _showSideLyrics = !_showSideLyrics;
        UpdateLyricsPlacement();
    }

    private void CloseSideLyricsClicked(object sender, RoutedEventArgs args)
    {
        _showSideLyrics = false;
        UpdateLyricsPlacement();
        PlayerLyricsShortcut.Focus(FocusState.Programmatic);
    }

    private void UpdateLyricsPlacement()
    {
        if (NowLyricsHost is null || SideLyricsHost is null || PlayerLyricsShortcut is null) return;
        bool side = CanShowSideLyrics && _showSideLyrics;
        var host = side ? SideLyricsHost : NowLyricsHost;
        if (!ReferenceEquals(NowLyricsPanel.Parent, host))
        {
            (NowLyricsPanel.Parent as Grid)?.Children.Remove(NowLyricsPanel);
            host.Children.Add(NowLyricsPanel);
        }
        SideLyrics.Width = Math.Min(295, Shell.ActualWidth * 0.36);
        SideLyrics.Visibility = side ? Visibility.Visible : Visibility.Collapsed;
        NowLyricsPanel.Visibility = side || NowTabs.SelectedItem == NowLyricsTab ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(PlayerLyricsShortcut, side ? "Đóng khung lời" : "Xem lời bài hát");
        UpdateRightQueueVisibility();
        UpdateLyricsRenderSubscription();
        QueueLyricsFollow();
    }

    private void OpenPlayerInformation(object sender, SelectorBarItem tab)
    {
        bool keyboard = sender is Button { FocusState: FocusState.Keyboard };
        bool compact = CompactPlayerMore.Visibility == Visibility.Visible;
        CompactPlayerFlyout.Hide();
        if (NowPlayingSection.Visibility != Visibility.Visible && sender is Button link)
        {
            _nowEntryButton = compact ? PlayerTrack : link;
        }
        ShowSection(NowPlayingSection, nowTab: tab);
        if (keyboard) tab.Focus(FocusState.Keyboard);
    }

    private void DismissNowPlayingClicked(object sender, RoutedEventArgs args) => DismissNowPlaying();

    private void DismissNowPlayingAccelerator(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (NowPlayingSection.Visibility == Visibility.Visible)
        {
            DismissNowPlaying();
            args.Handled = true;
        }
    }

    private void DismissNowPlaying()
    {
        ShowSection(_nowReturnSection ?? LibrarySection);
        _nowEntryButton?.Focus(FocusState.Programmatic);
        _nowEntryButton = null;
    }

    private void NowPlayingSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (NowInformation is null)
        {
            return;
        }

        double width = args.NewSize.Width;
        double height = args.NewSize.Height;
        bool spread = width >= 740 && height >= 245;
        double coverSize = spread ? Math.Clamp(Math.Min(width * 0.36, height - 150), 200, 400)
            : height < 265 ? 48 : 66;
        NowPlayingBody.ColumnSpacing = spread ? Math.Clamp(width * 0.075, 44, 108) : 12;

        NowCoverFrame.Width = coverSize;
        NowCoverFrame.Height = coverSize;
        NowCoverPlaceholder.FontSize = spread ? 54 : 22;
        NowRecord.Width = spread ? coverSize : double.NaN;
        NowRecord.Visibility = height < 204 ? Visibility.Collapsed : Visibility.Visible;
        Grid.SetColumnSpan(NowRecord, spread ? 1 : 2);
        Grid.SetRowSpan(NowRecord, spread ? 2 : 1);
        Grid.SetColumnSpan(NowCoverFrame, spread ? 2 : 1);
        Grid.SetColumn(NowIdentity, spread ? 0 : 1);
        Grid.SetColumnSpan(NowIdentity, spread ? 2 : 1);
        Grid.SetRow(NowIdentity, spread ? 1 : 0);
        NowTitle.FontSize = spread ? 30 : 20;

        Grid.SetRow(NowInformation, spread ? 0 : 1);
        Grid.SetRowSpan(NowInformation, spread ? 2 : 1);
        Grid.SetColumn(NowInformation, spread ? 1 : 0);
        Grid.SetColumnSpan(NowInformation, spread ? 1 : 2);
        QueueLyricsFollow();
    }

    private void NowTabChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (NowSignalPanel is null)
        {
            return;
        }

        bool lyrics = sender.SelectedItem == NowLyricsTab;
        bool queue = sender.SelectedItem == NowQueueTab;
        UpdateLyricsPlacement();
        NowQueuePanel.Visibility = queue ? Visibility.Visible : Visibility.Collapsed;
        NowSignalPanel.Visibility = sender.SelectedItem == NowSignalTab ? Visibility.Visible : Visibility.Collapsed;
        NowSecondaryHeader.Visibility = lyrics ? Visibility.Collapsed : Visibility.Visible;
        if (lyrics)
        {
            NowInformation.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
            NowInformation.BorderThickness = new Thickness(0);
            NowInformation.Padding = new Thickness(0);
        }
        else
        {
            NowInformation.Background = GetThemeBrush("AureliaSurfaceBrush");
            NowInformation.BorderBrush = GetThemeBrush("AureliaBorderBrush");
            NowInformation.BorderThickness = new Thickness(1);
            NowInformation.Padding = new Thickness(12);
        }
        UpdateNowLyricsOptions();
        if (lyrics)
        {
            QueueLyricsFollow();
        }
        if (queue)
        {
            UpdateNowQueue();
        }
    }

    private void ReturnToLyricsTabClicked(object sender, RoutedEventArgs args)
    {
        NowTabs.SelectedItem = NowLyricsTab;
    }

    private void BackToActiveLyricClicked(object sender, RoutedEventArgs args)
    {
        LyricsAutoScroll.IsChecked = true;
        ScrollToActiveLyricsLine(animate: _nowUiSettings.AnimationsEnabled);
    }

    private void UpdateNowLyricsOptions()
    {
    }

    private void QueueLyricsFollow()
    {
        if (!_nowFollowQueued && LyricsPaneVisible)
        {
            _nowFollowQueued = DispatcherQueue.TryEnqueue(() =>
            {
                _nowFollowQueued = false;
                ScrollToActiveLyricsLine(animate: false);
            });
        }
    }

    private sealed record QueueRowItem(int Offset, string Name, string Subtitle, LocalFolderTrack? LocalTrack);

    private void UpdateNowQueue()
    {
        bool nowQueueVisible = NowPlayingSection.Visibility == Visibility.Visible && NowTabs.SelectedItem == NowQueueTab;
        bool rightQueueVisible = RightQueuePane?.Visibility == Visibility.Visible;
        if (!nowQueueVisible && !rightQueueVisible)
        {
            return;
        }
        var local = _localQueue;
        var drive = _driveQueue;
        object? shown = (object?)local ?? drive;
        int count = local?.RemainingCount ?? drive?.RemainingCount ?? 0;
        if (ReferenceEquals(shown, _nowShownQueue) && count == _nowShownQueueCount)
        {
            return;
        }
        _nowShownQueue = shown;
        _nowShownQueueCount = count;
        var upcoming = local is not null
            ? local.GetUpcoming().Select((t, i) => new QueueRowItem(i, t.DisplayTitle, t.DisplayCredits, t)).ToArray()
            : drive?.GetUpcoming().Select((t, i) => new QueueRowItem(i, t.Name, "Google Drive", null)).ToArray();

        NowQueueItems.ItemsSource = upcoming;
        string? name = local?.Name ?? drive?.PlaylistName;
        NowQueuePlaylistName.Text = name ?? "";
        NowQueuePlaylistName.Visibility = name is null ? Visibility.Collapsed : Visibility.Visible;
        NowQueueEmpty.Text = local is not null ? "Không còn bài tiếp theo trong hàng đợi." :
            name is not null ? "Không còn bài tiếp theo trong playlist." :
            "Chưa có bài tiếp theo. Chọn một bài trong thư viện để tạo hàng đợi.";
        NowQueueItems.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        NowQueueEmpty.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;

        if (RightQueueItems is not null && RightQueueCount is not null && RightQueueEmpty is not null)
        {
            RightQueueItems.ItemsSource = upcoming;
            RightQueueCount.Text = count.ToString();
            RightQueueItems.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
            RightQueueEmpty.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private async void QueueItemClicked(object sender, RoutedEventArgs args)
    {
        if (_busy || _closing || sender is not Button { Tag: QueueRowItem item } || _localQueue is null) return;
        var target = _localQueue.JumpToUpcoming(item.Offset);
        if (target is null) return;
        _nowShownQueue = null;
        await PlayLocalFolderTrackAsync(_localQueue);
    }

    private void RemoveQueueItemClicked(object sender, RoutedEventArgs args)
    {
        if (sender is not Button { Tag: QueueRowItem item }) return;
        if (_localQueue is not null && _localQueue.RemoveUpcomingAt(item.Offset))
        {
            RefreshPlayerQueue();
        }
    }

    private void UpdateNowDriveStatus()
    {
        NowDriveStatus.Visibility = _driveNoticeForPlayback && NowPlayingSection.Visibility == Visibility.Visible
            ? Visibility.Visible : Visibility.Collapsed;
        PlaylistDriveStatus.Visibility = _driveNoticeForPlayback ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateNowPlayingTrack(TrackDetails? details)
    {
        var track = _visibleLyricsTrack;
        if (!ReferenceEquals(track, _nowIdentityTrack))
        {
            _nowIdentityTrack = track;
            _nowArtworkRequested = null;
            NowTitle.Text = TrackTitle.Text;
            NowArtist.Visibility = Visibility.Collapsed;
            NowCover.Source = null;
            NowAmbientArt.Source = null;
            GlobalAmbientArt.Source = null;
            NowCoverPlaceholder.Visibility = Visibility.Visible;
        }
        NowSource.Text = details is not null ? TrackSource.Text : "";
        bool isHiRes = details is not null && TrackFormat.IsHighResolution(details.Source.BitsPerSample, details.Source.SampleRate);
        bool isCdLossless = details is not null && !isHiRes && details.Source.QualityBadge == "CD Quality";
        NowHiResBadge.Visibility = isHiRes ? Visibility.Visible : Visibility.Collapsed;
        NowCdBadge.Visibility = isCdLossless ? Visibility.Visible : Visibility.Collapsed;
        NowQualityButton.Visibility = isHiRes || isCdLossless ? Visibility.Visible : Visibility.Collapsed;
        if (details is not null)
        {
            string tier = isHiRes ? "Hi-Res Audio" : isCdLossless ? "CD Lossless" : details.Source.Encoding;
            ToolTipService.SetToolTip(NowQualityButton, $"{tier} · {TrackSource.Text} — Bấm để xem chi tiết & FFT");
        }
        NowOpenButton.Visibility = details is null ? Visibility.Visible : Visibility.Collapsed;
        if (track is not null && !ReferenceEquals(_nowArtworkRequested, track))
        {
            _nowArtworkRequested = track;
            _ = LoadNowArtworkAsync(track);
        }
    }

    private async Task LoadNowArtworkAsync(LyricsTrack track)
    {
        try
        {
            var (tags, bytes) = await Task.Run(() =>
            {
                using var audio = TagLib.File.Create(track.AudioPath, TagLib.ReadStyle.None);
                return (AudioFileTags.FromTag(audio.Tag), ReadCoverBytes(audio.Tag));
            });
            if (!IsCurrentLyricsTrack(track))
            {
                return;
            }
            NowTitle.Text = tags.Title ?? TrackTitle.Text;
            if (!string.IsNullOrWhiteSpace(tags.Title))
            {
                TrackTitle.Text = tags.Title;
                AutomationProperties.SetName(PlayerTrack, $"Mở Đang phát · {TrackTitle.Text}");
            }
            NowArtist.Text = string.Join(" · ", new[] { tags.Artist ?? tags.AlbumArtist, tags.Album }.OfType<string>());
            NowArtist.Visibility = NowArtist.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            _ = UpdateSmtcMetadataAsync(NowTitle.Text, tags.Artist ?? tags.AlbumArtist, tags.Album, bytes);
            if (bytes is not null)
            {
                _ = UpdateVisualizerPaletteAsync(bytes, track);
                var cover = await DecodeCoverAsync(bytes, 720);
                var ambient = await DecodeCoverAsync(bytes, 72);
                if (IsCurrentLyricsTrack(track))
                {
                    NowCover.Source = cover;
                    NowAmbientArt.Source = ambient;
                    NowCoverPlaceholder.Visibility = Visibility.Collapsed;
                    SyncTrayPopover();
                }
            }
            else
            {
                _ = UpdateVisualizerPaletteAsync(null, track);
            }
        }
        catch (Exception error) when (AudioFileTags.IsReadError(error) || error is COMException)
        {
            Debug.WriteLine(error);
        }
    }
}
