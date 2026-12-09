using System.Diagnostics;
using System.Runtime.InteropServices;
using Aurelia.Audio;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using NAudio.CoreAudioApi;

namespace Aurelia.App;

public sealed partial class MainWindow
{
    private MMDeviceEnumerator? _outputDevices;
    private DefaultDeviceChangedEventArgs? _pendingOutputChange;
    private Task _outputSuspension = Task.CompletedTask;
    private bool _syncingOutputMode;
    private bool _syncingAudioDevices;
    private (TrackDetails? Track, bool HasSession, bool Suspended)? _displayedSignal;

    private sealed record AudioDeviceOption(string? Id, string Name);

    private void RefreshAudioDeviceList()
    {
        if (AudioDeviceSelector is null) return;
        _syncingAudioDevices = true;
        try
        {
            var options = LocalPlayer.ListOutputDevices()
                .Select(d => new AudioDeviceOption(d.Id, d.Name))
                .ToArray();
            AudioDeviceSelector.ItemsSource = options;
            AudioDeviceSelector.SelectedItem = options.FirstOrDefault(o =>
                string.Equals(o.Id, _player.PreferredDeviceId, StringComparison.Ordinal)) ?? options.FirstOrDefault();
        }
        finally
        {
            _syncingAudioDevices = false;
        }
    }

    private void RefreshAudioDevicesClicked(object sender, RoutedEventArgs args) => RefreshAudioDeviceList();

    private async void AudioDeviceSelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_syncingAudioDevices || _busy || _closing) return;
        if (AudioDeviceSelector.SelectedItem is not AudioDeviceOption option) return;
        string? targetId = option.Id;
        await RunCommandAsync(() => Task.Run(() => _player.SetPreferredDevice(targetId)));
        SaveSessionState();
    }

    private void StartWatchingAudioOutput()
    {
        MMDeviceEnumerator? devices = null;
        try
        {
            devices = new MMDeviceEnumerator();
            var notifications = devices.CreateNotificationClient(useSynchronizationContext: false);
            notifications.DefaultDeviceChanged += (_, change) =>
            {
                // This callback runs under a Windows audio lock. The display timer handles the change.
                if (change.Flow == DataFlow.Render && change.Role == Role.Console)
                {
                    Interlocked.Exchange(ref _pendingOutputChange, change);
                }
            };
            _outputDevices = devices;
        }
        catch (COMException exception)
        {
            devices?.Dispose();
            Debug.WriteLine(exception);
        }
    }

    private async Task UpdatePlaybackDisplayAsync()
    {
        if (_busy || _closing)
        {
            return;
        }

        if (TakeOutputChange())
        {
            await SuspendPlaybackForOutputChangeAsync();
            return;
        }

        if (UpdatePosition() is not { } snapshot)
        {
            return;
        }

        var interval = TimeSpan.FromMilliseconds(snapshot.IsPlaying && _lyrics?.HasWordTiming == true &&
            LyricsPaneVisible ? 40 : 150);
        if (_displayTimer.Interval != interval) _displayTimer.Interval = interval;

        if (snapshot.ReachedEnd)
        {
            if (_sleepAtTrackEnd)
            {
                _sleepAtTrackEnd = false;
                UpdateSleepTimerDisplay();
                return;
            }
            await MovePlaybackAsync(previous: false, completion: snapshot);
        }
    }

    private bool TakeOutputChange() => Interlocked.Exchange(ref _pendingOutputChange, null) is { } change &&
        _player.PreferredDeviceId is null && _player.IsOutputDifferentFrom(change.DeviceId);

    private void StartOpenedPlayback(string? automaticOutput, bool outputSuspended)
    {
        var pendingOutput = Volatile.Read(ref _pendingOutputChange);
        if (automaticOutput is not null && (outputSuspended || _player.IsOutputDifferentFrom(automaticOutput) ||
            pendingOutput is not null && _player.IsOutputDifferentFrom(pendingOutput.DeviceId)))
        {
            _player.SuspendOutput();
        }
        else
        {
            _player.SetPlaying(true);
        }
    }

    private Task SuspendPlaybackForOutputChangeAsync()
    {
        TimeSpan? pendingSeek = _seekTimer.IsRunning ? TimeSpan.FromSeconds(Timeline.Value) : null;
        _outputSuspension = RunCommandAsync(() => Task.Run(() => _player.SuspendOutput(pendingSeek)));
        return _outputSuspension;
    }

    private void OpenSignalPathClicked(object sender, RoutedEventArgs args) => OpenPlayerInformation(sender, NowSignalTab);

    private void PreferExclusiveClicked(object sender, RoutedEventArgs args) =>
        SetOutputPreference(ExclusiveCheck.IsChecked == true);

    private void SignalOutputModeChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!_syncingOutputMode && sender is ComboBox { IsEnabled: true, SelectedIndex: >= 0 } options)
        {
            SetOutputPreference(options.SelectedIndex == 1);
        }
    }

    private void SetOutputPreference(bool preferExclusive)
    {
        _player.SetPreferExclusive(preferExclusive);
        UpdateOutputModeControls(!_closing && !_busy && _driveCancellation is null);
    }

    private void UpdateOutputModeControls(bool ready)
    {
        _syncingOutputMode = true;
        try
        {
            AudioOutputButton.IsEnabled = ready;
            SignalProbeButton.IsEnabled = ready;
            ExclusiveCheck.IsEnabled = ready;
            SignalModeSelector.IsEnabled = ready;
            ExclusiveCheck.IsChecked = _player.PreferExclusive;
            SignalModeSelector.SelectedIndex = _player.PreferExclusive ? 1 : 0;
        }
        finally
        {
            _syncingOutputMode = false;
        }
        bool pending = _player.IsOutputModeChangePending;
        if (pending)
        {
            string message = _player.PreferExclusive
                ? "Aurelia sẽ thử Exclusive khi phát tiếp sau khi tạm dừng hoặc mở bài khác. Nếu thiết bị từ chối, Aurelia dùng Shared."
                : "Aurelia sẽ dùng tùy chọn Shared khi phát tiếp sau khi tạm dừng hoặc mở bài khác.";
            SignalPendingMode.Message = message;
            ExclusiveStatus.Text = message;
        }
        SignalPendingMode.IsOpen = pending;
        ExclusiveStatus.Visibility = pending ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateSignalPath(TrackDetails? track)
    {
        var state = (track, _player.HasPlaybackSession, _player.IsOutputSuspended);
        if (_displayedSignal == state)
        {
            return;
        }
        _displayedSignal = state;

        var path = AudioSignalPath.Describe(state.track, state.HasPlaybackSession, state.IsOutputSuspended);
        SignalSummary.Title = path.Title;
        SignalSummary.Message = path.Detail;
        SignalSummary.Severity = path.Status switch
        {
            AudioSignalStatus.Resampled or AudioSignalStatus.Suspended => InfoBarSeverity.Warning,
            AudioSignalStatus.MatchingPcm => InfoBarSeverity.Success,
            _ => InfoBarSeverity.Informational
        };
        SignalHiRes.Visibility = path.HiRes ? Visibility.Visible : Visibility.Collapsed;
        SignalFallback.Message = path.Fallback ?? "";
        SignalFallback.IsOpen = path.Fallback is not null;
        SignalSteps.ItemsSource = path.Steps;
        PlayerOutputMode.Text = path.ChipLabel;
        SignalGoodIcon.Visibility = path.Status == AudioSignalStatus.MatchingPcm ? Visibility.Visible : Visibility.Collapsed;
        SignalDspIcon.Visibility = path.Status == AudioSignalStatus.Dsp ? Visibility.Visible : Visibility.Collapsed;
        SignalWarningIcon.Visibility = path.Status is AudioSignalStatus.Resampled or AudioSignalStatus.Suspended ? Visibility.Visible : Visibility.Collapsed;
        SignalNeutralIcon.Visibility = SignalGoodIcon.Visibility == Visibility.Visible || SignalDspIcon.Visibility == Visibility.Visible ||
            SignalWarningIcon.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        ToolTipService.SetToolTip(PlayerSignalButton, $"{path.ChipLabel} · {path.Detail}");
        AutomationProperties.SetName(PlayerSignalButton, $"Xem đường tín hiệu âm thanh · {path.Title}");
        FormatDetails.Text = string.Join('\n', path.Steps.Select(step => $"{step.Title} · {step.Detail}"));

        string deviceName = state.track?.OutputDeviceName ?? "Thiết bị mặc định của Windows";
        SidebarDeviceName.Text = deviceName;
        AudioCardDeviceName.Text = deviceName;
        SidebarOutputMode.Text = state.track is not null
            ? $"{path.ChipLabel} · {state.track.Source.BitsPerSample}/{state.track.Source.SampleRate / 1000d:0.#}"
            : path.ChipLabel;
        AudioCardSignalStatus.Text = $"{path.Title} · {path.Detail}";
        string dotBrushKey = path.Status switch
        {
            AudioSignalStatus.MatchingPcm => "AureliaSignalGoodBrush",
            AudioSignalStatus.Dsp => "AureliaSignalDspBrush",
            AudioSignalStatus.Resampled or AudioSignalStatus.Suspended => "AureliaSignalWarningBrush",
            _ => "AureliaMutedBrush"
        };
        SidebarSignalDot.Fill = GetThemeBrush(dotBrushKey);
    }

    private async void AudioOutputClicked(object sender, RoutedEventArgs args)
    {
        if (_busy || _closing || _driveCancellation is not null || Content.XamlRoot is not { } root)
        {
            return;
        }

        var details = new TextBlock
        {
            Text = "Đang kiểm tra thiết bị phát mặc định…",
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true
        };
        var dialog = new ContentDialog
        {
            Title = "Đầu ra âm thanh",
            XamlRoot = root,
            RequestedTheme = Shell.RequestedTheme,
            Content = new ScrollViewer { Content = details, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            CloseButtonText = "Đóng",
            DefaultButton = ContentDialogButton.Close
        };
        bool closed = false;
        dialog.Closed += (_, _) => closed = true;
        dialog.Opened += async (_, _) =>
        {
            string result;
            try
            {
                AudioOutputReport report = await Task.Run(AudioOutputDiagnostics.ReadDefault);
                var formats = report.ExclusiveFormats.Select(row => AudioSignalPath.Format(row.Input) + " → " +
                    (row.Output is { } output ? AudioSignalPath.Format(output) : "Không có định dạng tương thích"));
                result = $"Thiết bị mặc định · {report.DeviceName ?? "Không rõ tên"}\n" +
                    $"Bộ trộn Shared · {AudioSignalPath.Format(report.SharedMix)}\n\n" +
                    $"Định dạng Exclusive do Windows báo\n{string.Join('\n', formats)}";
            }
            catch (Exception exception) when (exception is COMException or InvalidOperationException or NotSupportedException)
            {
                result = $"Không đọc được thông tin đầu ra. Kiểm tra mục Âm thanh của Windows. (0x{exception.HResult:X8})";
            }

            if (!closed && !_closing)
            {
                details.Text = result;
            }
        };

        await dialog.ShowAsync();
    }
}
