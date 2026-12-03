using System.Diagnostics;
using System.Runtime.InteropServices;
using Aurelia.Audio;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NAudio.CoreAudioApi;

namespace Aurelia.App;

public sealed partial class MainWindow
{
    private MMDeviceEnumerator? _outputDevices;
    private DefaultDeviceChangedEventArgs? _pendingOutputChange;
    private Task _outputSuspension = Task.CompletedTask;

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

    private async void PreferExclusiveClicked(object sender, RoutedEventArgs args)
    {
        bool requested = ExclusiveCheck.IsChecked == true;
        TimeSpan? pendingSeek = _seekTimer.IsRunning ? TimeSpan.FromSeconds(Timeline.Value) : null;
        await RunCommandAsync(() => Task.Run(() => _player.SetPreferExclusive(requested, pendingSeek)));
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
                var formats = report.ExclusiveFormats.Select(row => SignalFormat(row.Input) + " → " +
                    (row.Output is { } output ? SignalFormat(output) : "Không có định dạng tương thích"));
                result = $"Thiết bị mặc định · {report.DeviceName ?? "Không rõ tên"}\n" +
                    $"Bộ trộn Shared · {SignalFormat(report.SharedMix)}\n\n" +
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

    private static string SignalFormat(TrackFormat format)
    {
        string type = format.Encoding switch
        {
            "Pcm" => "PCM",
            "IeeeFloat" => "Float",
            _ => format.Encoding
        };
        return $"{type} {Describe(format)}";
    }

    private static string DescribeExclusiveFallback(ExclusiveFallback fallback) => fallback.Reason switch
    {
        ExclusiveFallbackReason.UnsupportedFormat => "Dùng Shared vì không có định dạng Exclusive tương thích.",
        _ => $"Dùng Shared vì Windows từ chối mở Exclusive (0x{fallback.ErrorCode:X8})."
    };
}
