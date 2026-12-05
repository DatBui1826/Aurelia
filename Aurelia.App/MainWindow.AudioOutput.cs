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
    private (TrackDetails? Track, bool HasSession, bool Suspended)? _displayedSignal;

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

        if (UpdatePosition() is { ReachedEnd: true } snapshot)
        {
            await AdvanceDriveQueueAsync(snapshot);
        }
    }

    private bool TakeOutputChange() => Interlocked.Exchange(ref _pendingOutputChange, null) is { } change &&
        _player.IsOutputDifferentFrom(change.DeviceId);

    private Task SuspendPlaybackForOutputChangeAsync()
    {
        TimeSpan? pendingSeek = _seekTimer.IsRunning ? TimeSpan.FromSeconds(Timeline.Value) : null;
        _outputSuspension = RunCommandAsync(() => Task.Run(() => _player.SuspendOutput(pendingSeek)));
        return _outputSuspension;
    }

    private void OpenSignalPathClicked(object sender, RoutedEventArgs args)
    {
        bool keyboard = sender is Button { FocusState: FocusState.Keyboard };
        if (sender is Button link && NowPlayingSection.Visibility != Visibility.Visible)
        {
            _nowEntryButton = link;
        }
        ShowSection(NowPlayingSection, nowTab: NowSignalTab);
        if (keyboard)
        {
            NowSignalTab.Focus(FocusState.Keyboard);
        }
    }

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
        PlayerOutputMode.Text = path.OutputLabel;
        ToolTipService.SetToolTip(PlayerSignalButton, $"Đường tín hiệu · {path.Title}");
        AutomationProperties.SetName(PlayerSignalButton, $"Xem đường tín hiệu âm thanh · {path.Title}");
        FormatDetails.Text = string.Join('\n', path.Steps.Select(step => $"{step.Title} · {step.Detail}"));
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
