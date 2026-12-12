using Aurelia.Audio;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace Aurelia.App;

public sealed partial class MainWindow
{
    private bool _shufflePlayback;
    private bool _repeatTrack;

    private void RefreshPlayerQueue()
    {
        _preloadedNextPath = null;
        _player.PreloadNext(null);
        _nowShownQueue = null;
        UpdateNowQueue();
        UpdatePlayerTransport();
    }

    private void UpdatePlayerTransport()
    {
        bool ready = !_closing && !_busy && _driveCancellation is null && _player.Track is not null;
        int count = _localQueue?.Tracks.Length ?? _driveQueue?.Tracks.Length ?? 0;
        PlayerShuffle.IsChecked = CompactShuffle.IsChecked = _shufflePlayback;
        PlayerRepeat.IsChecked = CompactRepeat.IsChecked = _repeatTrack;
        PlayerRepeatIcon.Symbol = CompactRepeatIcon.Symbol = _repeatTrack ? Symbol.RepeatOne : Symbol.RepeatAll;
        PlayerShuffle.IsEnabled = CompactShuffle.IsEnabled = ready && count > 1;
        PlayerRepeat.IsEnabled = CompactRepeat.IsEnabled = ready;
        PlayerPrevious.IsEnabled = CompactPrevious.IsEnabled = ready && HasTrackInDirection(previous: true);
        PlayerNext.IsEnabled = CompactNext.IsEnabled = ready && HasTrackInDirection(previous: false);
    }

    private bool HasTrackInDirection(bool previous) => _localQueue?.Peek(previous) is not null || _driveQueue?.Peek(previous) is not null;

    private void ShufflePlaybackClicked(object sender, RoutedEventArgs args)
    {
        _shufflePlayback = ((ToggleButton)sender).IsChecked == true;
        _localQueue?.SetShuffle(_shufflePlayback);
        _driveQueue?.SetShuffle(_shufflePlayback);
        RefreshPlayerQueue();
    }

    private void RepeatTrackClicked(object sender, RoutedEventArgs args)
    {
        _repeatTrack = ((ToggleButton)sender).IsChecked == true;
        if (_repeatTrack)
        {
            _preloadedNextPath = null;
            _player.PreloadNext(null);
        }
        UpdatePlayerTransport();
    }

    private async void PreviousTrackClicked(object sender, RoutedEventArgs args) => await MovePlaybackAsync(previous: true);
    private async void NextTrackClicked(object sender, RoutedEventArgs args) => await MovePlaybackAsync(previous: false);

    private async Task MovePlaybackAsync(bool previous, PlaybackSnapshot? completion = null)
    {
        if (_closing || _busy || _driveCancellation is not null) return;
        if (completion is not null && _repeatTrack)
        {
            try
            {
                await RunCommandAsync(() => Task.Run(() =>
                {
                    _player.Seek(TimeSpan.Zero);
                    if (!_player.IsOutputSuspended) _player.SetPlaying(true);
                }), propagateError: true);
            }
            catch (Exception error)
            {
                _repeatTrack = false;
                if (!_closing)
                {
                    UpdatePlayerTransport();
                    ShowError(error);
                }
            }
            return;
        }

        if (_localQueue is not null) await MoveLocalQueueAsync(previous, automatic: completion is not null);
        else await MoveDriveQueueAsync(previous, completion);
    }
}
