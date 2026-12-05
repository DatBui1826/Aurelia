using System.Diagnostics;
using System.Runtime.InteropServices;
using Aurelia.App.Drive;
using Aurelia.Audio;
using Microsoft.UI.Xaml;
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
    private ExploreCard? _nowExploreSample;
    private LyricsTrack? _nowArtworkRequested;
    private DrivePlaybackQueue? _nowShownQueue;
    private int _nowShownQueueCount = -1;
    private bool _nowFollowQueued;
    private bool _driveNoticeForPlayback;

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
        double coverSize = spread ? Math.Clamp(Math.Min(width * 0.34, height - 110), 140, 340)
            : height < 265 ? 48 : 66;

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
        NowLyricsPanel.Visibility = lyrics ? Visibility.Visible : Visibility.Collapsed;
        NowQueuePanel.Visibility = queue ? Visibility.Visible : Visibility.Collapsed;
        NowSignalPanel.Visibility = sender.SelectedItem == NowSignalTab ? Visibility.Visible : Visibility.Collapsed;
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

    private void UpdateNowLyricsOptions() => LyricsTrackControls.Visibility =
        _visibleLyricsTrack is not null && NowTabs.SelectedItem == NowLyricsTab ? Visibility.Visible : Visibility.Collapsed;

    private void QueueLyricsFollow()
    {
        if (!_nowFollowQueued && NowPlayingSection.Visibility == Visibility.Visible)
        {
            _nowFollowQueued = DispatcherQueue.TryEnqueue(() =>
            {
                _nowFollowQueued = false;
                ScrollToActiveLyricsLine(animate: false);
            });
        }
    }

    private void UpdateNowQueue()
    {
        if (NowPlayingSection.Visibility != Visibility.Visible || NowTabs.SelectedItem != NowQueueTab)
        {
            return;
        }
        var queue = _driveQueue;
        int count = queue?.RemainingCount ?? 0;
        if (ReferenceEquals(queue, _nowShownQueue) && count == _nowShownQueueCount)
        {
            return;
        }
        _nowShownQueue = queue;
        _nowShownQueueCount = count;
        NowQueueItems.ItemsSource = queue?.GetUpcoming();
        NowQueueItems.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        NowQueueEmpty.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateNowDriveStatus() => NowDriveStatus.Visibility =
        _driveNoticeForPlayback && NowPlayingSection.Visibility == Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;

    private void UpdateNowPlayingTrack(TrackDetails? details)
    {
        var track = _visibleLyricsTrack;
        var sample = _playingExploreSample;
        if (!ReferenceEquals(track, _nowIdentityTrack) || !ReferenceEquals(sample, _nowExploreSample))
        {
            _nowIdentityTrack = track;
            _nowExploreSample = sample;
            _nowArtworkRequested = null;
            NowTitle.Text = TrackTitle.Text;
            NowArtist.Visibility = Visibility.Collapsed;
            NowCover.Source = null;
            NowAmbientArt.Source = null;
            NowExploreCover.Background = sample?.Cover;
            NowExploreCover.Visibility = sample is null ? Visibility.Collapsed : Visibility.Visible;
            NowCoverPlaceholder.Visibility = sample is null ? Visibility.Visible : Visibility.Collapsed;
        }
        NowSource.Text = details is not null ? TrackSource.Text : "";
        NowSource.Visibility = details is not null ? Visibility.Visible : Visibility.Collapsed;
        NowOpenButton.Visibility = details is null ? Visibility.Visible : Visibility.Collapsed;
        if (track is not null && NowPlayingSection.Visibility == Visibility.Visible &&
            !ReferenceEquals(_nowArtworkRequested, track))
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
            NowArtist.Text = string.Join(" · ", new[] { tags.Artist ?? tags.AlbumArtist, tags.Album }.OfType<string>());
            NowArtist.Visibility = NowArtist.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (bytes is not null)
            {
                var cover = await DecodeCoverAsync(bytes, 720);
                if (IsCurrentLyricsTrack(track))
                {
                    NowCover.Source = cover;
                    NowAmbientArt.Source = cover;
                    NowCoverPlaceholder.Visibility = Visibility.Collapsed;
                }
            }
        }
        catch (Exception error) when (AudioFileTags.IsReadError(error) || error is COMException)
        {
            Debug.WriteLine(error);
        }
    }
}
