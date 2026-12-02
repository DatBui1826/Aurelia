using System.Runtime.InteropServices;
using Aurelia.Audio;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Aurelia.App;

public sealed partial class MainWindow
{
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
}
