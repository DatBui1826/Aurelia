using Aurelia.Audio;
using Aurelia.App.Drive;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.Windows.Storage.Pickers;

namespace Aurelia.App;

public sealed partial class MainWindow : Window
{
    private readonly LocalPlayer _player = new();
    private readonly DispatcherQueueTimer _displayTimer;
    private readonly DispatcherQueueTimer _seekTimer;
    private bool _busy;
    private bool _closing;
    private bool _updatingTimeline;
    private Exception? _lastPlaybackError;
    private CancellationTokenSource? _driveCancellation;

    public MainWindow()
    {
        InitializeComponent();
        AppWindow.Resize(new Windows.Graphics.SizeInt32(780, 500));

        _displayTimer = DispatcherQueue.CreateTimer();
        _displayTimer.Interval = TimeSpan.FromMilliseconds(150);
        _displayTimer.Tick += (_, _) => UpdatePosition();
        _displayTimer.Start();

        _seekTimer = DispatcherQueue.CreateTimer();
        _seekTimer.Interval = TimeSpan.FromMilliseconds(200);
        _seekTimer.IsRepeating = false;
        _seekTimer.Tick += async (_, _) => await SeekAsync();
        Closed += OnClosed;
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
                _player.TogglePlayback();
            });
        });
    }

    private async void DriveClicked(object sender, RoutedEventArgs args)
    {
        if (_closing || _driveCancellation is not null)
        {
            return;
        }

        using var cancellation = new CancellationTokenSource();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        _driveCancellation = cancellation;
        DriveButton.IsEnabled = false;
        CancelDriveButton.Visibility = Visibility.Visible;
        ShowDriveStatus(InfoBarSeverity.Informational, "Đang chờ bạn chọn một file FLAC trong trình duyệt…");
        var progress = new Progress<string>(message =>
        {
            if (!_closing && _driveCancellation == cancellation && !timeout.IsCancellationRequested)
            {
                ShowDriveStatus(InfoBarSeverity.Informational, message);
            }
        });

        try
        {
            var result = await DriveProbe.RunAsync(progress, timeout.Token);
            if (!_closing)
            {
                if (result is null)
                {
                    ShowDriveStatus(InfoBarSeverity.Informational, "Bạn đã hủy chọn file.");
                }
                else
                {
                    ShowDriveStatus(InfoBarSeverity.Success,
                        $"Đã tải thử {result.Name} ({result.Size:N0} byte). FLAC · {Describe(result.Format)}.");
                }
            }
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            if (!_closing)
            {
                if (cancellation.IsCancellationRequested)
                {
                    ShowDriveStatus(InfoBarSeverity.Informational, "Đã hủy thử Google Drive.");
                }
                else
                {
                    ShowDriveStatus(InfoBarSeverity.Warning, "Đã hết thời gian chờ Google Drive. Hãy thử lại.");
                }
            }
        }
        catch (Exception exception)
        {
            if (!_closing)
            {
                string message = exception switch
                {
                    DriveProbeException => exception.Message,
                    InvalidDataException or EndOfStreamException => "Dữ liệu tải về thiếu hoặc sai định dạng FLAC.",
                    System.Text.Json.JsonException => "Không đọc được dữ liệu Google. Hãy kiểm tra file cấu hình OAuth và thử lại.",
                    HttpRequestException or OperationCanceledException => "Không kết nối được với Google Drive. Hãy thử lại.",
                    _ => $"Không thể mở Google Picker hoặc đọc file. Hãy thử lại. (0x{exception.HResult:X8})"
                };
                ShowDriveStatus(InfoBarSeverity.Error, message);
            }
        }
        finally
        {
            _driveCancellation = null;
            if (!_closing)
            {
                CancelDriveButton.Visibility = Visibility.Collapsed;
                DriveButton.IsEnabled = true;
            }
        }
    }

    private void CancelDriveClicked(object sender, RoutedEventArgs args) => _driveCancellation?.Cancel();

    private void ShowDriveStatus(InfoBarSeverity severity, string message)
    {
        DriveNotice.Severity = severity;
        DriveNotice.Message = message;
        DriveNotice.IsOpen = true;
    }

    private async void PlayClicked(object sender, RoutedEventArgs args)
    {
        if (_seekTimer.IsRunning)
        {
            _seekTimer.Stop();
            TimeSpan target = TimeSpan.FromSeconds(Timeline.Value);
            await RunCommandAsync(() => Task.Run(() =>
            {
                _player.Seek(target);
                _player.TogglePlayback();
            }));
            return;
        }

        await RunCommandAsync(() => Task.Run(_player.TogglePlayback));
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

    private async Task RunCommandAsync(Func<Task> command)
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
        catch (Exception exception)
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
                await Task.Run(_player.Dispose);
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
        TrackTitle.Text = track?.FileName ?? "Chưa chọn bài hát";
        Duration.Text = FormatTime(track?.Duration ?? TimeSpan.Zero);
        FormatDetails.Visibility = track is null ? Visibility.Collapsed : Visibility.Visible;
        if (track is not null)
        {
            FormatDetails.Text = $"Nguồn {track.Source.Encoding} · {Describe(track.Source)}\n" +
                $"PCM giải mã · {Describe(track.Decoded)}\n" +
                $"WASAPI Shared · {Describe(track.Output)} (luồng)\n" +
                $"Bộ trộn Windows · {Describe(track.Mix)}";
        }

        _updatingTimeline = true;
        Timeline.Maximum = Math.Max(1, track?.Duration.TotalSeconds ?? 0);
        _updatingTimeline = false;
        UpdateEnabled();
    }

    private void UpdatePosition()
    {
        if (_busy || _closing || _seekTimer.IsRunning)
        {
            return;
        }

        try
        {
            PlaybackSnapshot snapshot = _player.GetSnapshot();
            PlayButton.Content = snapshot.IsPlaying ? "Tạm dừng" : "Phát";
            Elapsed.Text = FormatTime(snapshot.Position);
            _updatingTimeline = true;
            Timeline.Value = snapshot.Position.TotalSeconds;
            _updatingTimeline = false;
            if (snapshot.Error is not null && snapshot.Error != _lastPlaybackError)
            {
                _lastPlaybackError = snapshot.Error;
                ShowError(snapshot.Error);
            }
        }
        catch (Exception exception)
        {
            if (_lastPlaybackError is null)
            {
                _lastPlaybackError = exception;
                ShowError(exception);
            }
        }
    }

    private void UpdateEnabled()
    {
        OpenButton.IsEnabled = !_busy;
        PlayButton.IsEnabled = !_busy && _player.Track is not null;
        Timeline.IsEnabled = PlayButton.IsEnabled;
    }

    private void ShowError(Exception exception)
    {
        ErrorNotice.Message = exception is InvalidDataException or EndOfStreamException
            ? "File thiếu dữ liệu hoặc sai định dạng. Hãy thử một file FLAC hoặc WAV khác."
            : $"Hãy kiểm tra file và thiết bị âm thanh rồi thử lại. ({exception.GetType().Name}, 0x{exception.HResult:X8})";
        ErrorNotice.IsOpen = true;
    }

    private async void OnClosed(object sender, WindowEventArgs args)
    {
        _closing = true;
        _driveCancellation?.Cancel();
        _displayTimer.Stop();
        _seekTimer.Stop();
        if (!_busy)
        {
            await Task.Run(_player.Dispose);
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
