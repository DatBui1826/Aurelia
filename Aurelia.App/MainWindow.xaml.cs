using System.Runtime.InteropServices;
using Aurelia.Audio;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.Windows.Storage.Pickers;

namespace Aurelia.App;

public sealed partial class MainWindow : Window
{
    private const string PauseText = "Tạm dừng";
    private readonly LocalPlayer _player = new();
    private readonly DispatcherQueueTimer _displayTimer;
    private readonly DispatcherQueueTimer _seekTimer;
    private bool _busy;
    private bool _closing;
    private bool _updatingTimeline;
    private Exception? _lastPlaybackError;

    public MainWindow()
    {
        InitializeComponent();
        DriveTracks.AddHandler(UIElement.PointerWheelChangedEvent,
            new PointerEventHandler(DriveTracksPointerWheelChanged), handledEventsToo: true);
        AppWindow.Resize(new Windows.Graphics.SizeInt32(780, 500));

        _displayTimer = DispatcherQueue.CreateTimer();
        _displayTimer.Interval = TimeSpan.FromMilliseconds(150);
        _displayTimer.Tick += async (_, _) => await UpdatePlaybackDisplayAsync();
        _displayTimer.Start();

        _seekTimer = DispatcherQueue.CreateTimer();
        _seekTimer.Interval = TimeSpan.FromMilliseconds(200);
        _seekTimer.IsRepeating = false;
        _seekTimer.Tick += async (_, _) => await SeekAsync();
        StartWatchingAudioOutput();
        Closed += OnClosed;
        _ = InitializeDriveAsync();
    }

    private async void OpenClicked(object sender, RoutedEventArgs args)
    {
        await RunCommandAsync(async () =>
        {
            var picker = new FileOpenPicker(AppWindow.Id);
            picker.FileTypeFilter.Add(".flac");
            picker.FileTypeFilter.Add(".wav");
            var file = await picker.PickSingleFileAsync();
            if (file is null || _closing)
            {
                return;
            }

            string path = file.Path;
            await Task.Run(() =>
            {
                _player.Open(path);
                ReleaseDriveFile();
                _openedLyricsTrack = LyricsTrack.ForLocalFile(path);
                _player.TogglePlayback();
            });
        });
    }

    private async void PlayClicked(object sender, RoutedEventArgs args)
    {
        if (_busy || _closing)
        {
            return;
        }

        bool play = !Equals(PlayButton.Content, PauseText);
        bool outputChanged = TakeOutputChange();
        TimeSpan? target = _seekTimer.IsRunning ? TimeSpan.FromSeconds(Timeline.Value) : null;
        await RunCommandAsync(() => Task.Run(() =>
        {
            if (outputChanged)
            {
                _player.SuspendOutput(target);
            }
            else if (target is { } position)
            {
                _player.Seek(position);
            }

            _player.SetPlaying(play);
        }));
    }

    private void TimelineChanged(object sender, RangeBaseValueChangedEventArgs args)
    {
        if (_updatingTimeline || _busy || _player.Track is null)
        {
            return;
        }

        Elapsed.Text = FormatTime(TimeSpan.FromSeconds(args.NewValue));
        _seekTimer.Stop();
        _seekTimer.Start();
    }

    private async Task SeekAsync()
    {
        bool restoreFocus = Timeline.FocusState == FocusState.Keyboard;
        TimeSpan target = TimeSpan.FromSeconds(Timeline.Value);
        await RunCommandAsync(() => Task.Run(() => _player.Seek(target)));
        if (restoreFocus && !_closing && Timeline.IsEnabled)
        {
            Timeline.Focus(FocusState.Keyboard);
        }
    }

    private async Task RunCommandAsync(Func<Task> command, bool propagateError = false)
    {
        if (_busy || _closing)
        {
            return;
        }

        _busy = true;
        _seekTimer.Stop();
        UpdateEnabled();
        ErrorNotice.IsOpen = false;
        _lastPlaybackError = null;
        try
        {
            await command();
        }
        catch (Exception exception) when (!propagateError)
        {
            if (!_closing)
            {
                ShowError(exception);
            }
        }
        finally
        {
            _busy = false;
            if (_closing)
            {
                await Task.Run(DisposePlayer);
            }
            else
            {
                UpdateTrack();
                UpdatePosition();
            }
        }
    }

    private void UpdateTrack()
    {
        TrackDetails? track = _player.Track;
        TrackTitle.Text = _playingDriveName ?? track?.FileName ?? "Chưa chọn bài hát";
        Duration.Text = FormatTime(track?.Duration ?? TimeSpan.Zero);
        FormatDetails.Visibility = track is null ? Visibility.Collapsed : Visibility.Visible;
        AudioOutputStatus.Visibility = _player.IsOutputSuspended ? Visibility.Visible : Visibility.Collapsed;
        UpdateExclusiveStatus();
        if (track is not null)
        {
            bool hasSession = _player.HasPlaybackSession;
            string endpoint = hasSession ? track.OutputDeviceName ?? "Thiết bị mặc định" : "Chưa mở luồng";
            string details = $"Thiết bị phát · {endpoint}\n" +
                $"Nguồn {track.Source.Encoding} · {Describe(track.Source)}\n" +
                $"PCM giải mã · {SignalFormat(track.Decoded)}";
            if (hasSession)
            {
                string role = track.IsEqualized ? "sau PEQ" : "luồng";
                details += $"\nWASAPI {track.OutputMode} · {SignalFormat(track.Output)} ({role})";
                if (track.OutputMode == PlaybackMode.Shared)
                {
                    details += $"\nBộ trộn Windows · {SignalFormat(track.Mix)}";
                }
                if (track.Fallback is { } fallback)
                {
                    details += $"\n{DescribeExclusiveFallback(fallback)}";
                }
            }
            FormatDetails.Text = details;
        }

        _updatingTimeline = true;
        Timeline.Maximum = Math.Max(1, track?.Duration.TotalSeconds ?? 0);
        _updatingTimeline = false;
        RefreshLyricsTrack(track is null ? null : _openedLyricsTrack);
        UpdateEnabled();
    }

    private PlaybackSnapshot? UpdatePosition()
    {
        if (_busy || _closing || _seekTimer.IsRunning)
        {
            return null;
        }

        try
        {
            PlaybackSnapshot snapshot = _player.GetSnapshot();
            if (LocalPlayer.IsOutputLost(snapshot.Error))
            {
                _ = SuspendPlaybackForOutputChangeAsync();
                return null;
            }

            PlayButton.Content = snapshot.IsPlaying ? PauseText : "Phát";
            Elapsed.Text = FormatTime(snapshot.Position);
            _updatingTimeline = true;
            Timeline.Value = snapshot.Position.TotalSeconds;
            _updatingTimeline = false;
            UpdateLyricsPosition(snapshot.Position);
            if (snapshot.Error is not null && snapshot.Error != _lastPlaybackError)
            {
                _lastPlaybackError = snapshot.Error;
                ShowError(snapshot.Error);
            }

            return snapshot;
        }
        catch (Exception exception)
        {
            if (_lastPlaybackError is null)
            {
                _lastPlaybackError = exception;
                ShowError(exception);
            }

            return null;
        }
    }

    private void UpdateEnabled()
    {
        bool ready = !_busy && _driveCancellation is null;
        OpenButton.IsEnabled = ready || (!_busy && _refreshingFoldersOnStartup);
        AudioOutputButton.IsEnabled = ready;
        ExclusiveCheck.IsEnabled = ready;
        ExclusiveCheck.IsChecked = _player.PreferExclusive;
        PlayButton.IsEnabled = !_busy && (_driveCancellation is null || _driveAllowsPlaybackControls) && _player.Track is not null;
        Timeline.IsEnabled = PlayButton.IsEnabled;
        EqConfigureButton.IsEnabled = ready;
        EqToggleButton.IsEnabled = ready && _eqSelection.Current.Settings is not null;
        EqToggleButton.Content = _eqSelection.Current.Enabled ? "Tắt PEQ" : "Bật PEQ";
        EqUndoButton.IsEnabled = ready && _eqSelection.Previous is not null;
        UpdateDriveControls();
        UpdateLyricsControls();
    }

    private void ShowError(Exception exception)
    {
        ErrorNotice.Message = exception switch
        {
            COMException when _player.IsOutputSuspended =>
                $"Chưa mở được đầu ra âm thanh. Chọn thiết bị trong Windows rồi bấm Phát lại. (0x{exception.HResult:X8})",
            InvalidDataException or EndOfStreamException =>
                "File thiếu dữ liệu hoặc sai định dạng. Hãy thử một file FLAC hoặc WAV khác.",
            _ => $"Hãy kiểm tra file và thiết bị âm thanh rồi thử lại. ({exception.GetType().Name}, 0x{exception.HResult:X8})"
        };
        ErrorNotice.IsOpen = true;
        _eqDialog?.ReportPlaybackError(ErrorNotice.Message);
    }

    private async void OnClosed(object sender, WindowEventArgs args)
    {
        _closing = true;
        _driveCancellation?.Cancel();
        _lyricsLookupCancellation?.Cancel();
        _openedLyricsTrack?.Prefetch?.Dispose();
        _displayTimer.Stop();
        _seekTimer.Stop();
        _outputDevices?.Dispose();
        if (!_busy)
        {
            await Task.Run(DisposePlayer);
        }
    }

    private static string Describe(TrackFormat format)
    {
        string bits = format.ContainerBits == format.BitsPerSample ? $"{format.BitsPerSample} bit" :
            $"{format.BitsPerSample} bit trong mẫu {format.ContainerBits} bit";
        return $"{bits} / {format.SampleRate / 1000d:0.###} kHz · {format.Channels} kênh";
    }

    private static string FormatTime(TimeSpan position)
        => position.TotalHours >= 1 ? position.ToString(@"h\:mm\:ss") : position.ToString(@"m\:ss");
}
