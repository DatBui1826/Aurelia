using System.Diagnostics;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json.Serialization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Aurelia.App;

public sealed partial class MainWindow
{
    private readonly ListeningStatsStore _statsStore = new(Path.Combine(DataDirectory, "library.db"));
    private string? _statsTrackPath;
    private string _statsTrackTitle = "";
    private string _statsTrackArtist = "";
    private double _statsAccumulatedSeconds;
    private bool _statsPlayCounted;
    private long _statsLastTick;

    private static readonly HttpClient UpdateHttp = CreateUpdateHttpClient();

    private static HttpClient CreateUpdateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Aurelia-Lossless-Player/1.1");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    private sealed record GitHubReleaseInfo(
        [property: JsonPropertyName("tag_name")] string? TagName,
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("body")] string? Body,
        [property: JsonPropertyName("html_url")] string? HtmlUrl);

    private void UpdateListeningStatsTick(bool isPlaying)
    {
        string? activePath = _openedLyricsTrack?.AudioPath;
        if (!string.Equals(activePath, _statsTrackPath, StringComparison.OrdinalIgnoreCase))
        {
            FlushListeningStats();
            _statsTrackPath = activePath;
            _statsTrackTitle = TrackTitle.Text;
            _statsTrackArtist = NowArtist.Text.Split('·')[0].Trim();
            _statsAccumulatedSeconds = 0;
            _statsPlayCounted = false;
            _statsLastTick = Stopwatch.GetTimestamp();
            return;
        }

        if (activePath is null) return;
        if (!string.IsNullOrWhiteSpace(NowTitle.Text) && NowTitle.Text != "Chưa chọn bài hát")
        {
            _statsTrackTitle = NowTitle.Text;
        }
        if (!string.IsNullOrWhiteSpace(NowArtist.Text))
        {
            _statsTrackArtist = NowArtist.Text.Split('·')[0].Trim();
        }

        long now = Stopwatch.GetTimestamp();
        if (isPlaying && _statsLastTick > 0)
        {
            double delta = Math.Clamp(Stopwatch.GetElapsedTime(_statsLastTick, now).TotalSeconds, 0, 1.5);
            _statsAccumulatedSeconds += delta;
            if (!_statsPlayCounted && _statsAccumulatedSeconds >= 15.0)
            {
                _statsPlayCounted = true;
                double flushSec = _statsAccumulatedSeconds;
                _statsAccumulatedSeconds = 0;
                string p = activePath, t = _statsTrackTitle, a = _statsTrackArtist;
                _ = Task.Run(() =>
                {
                    try { _statsStore.Record(p, t, a, flushSec, incrementPlayCount: true); }
                    catch (Exception ex) { Debug.WriteLine(ex); }
                });
            }
        }
        _statsLastTick = now;
    }

    private void FlushListeningStats()
    {
        if (_statsTrackPath is null || _statsAccumulatedSeconds < 2.0) return;
        string p = _statsTrackPath, t = _statsTrackTitle, a = _statsTrackArtist;
        double sec = _statsAccumulatedSeconds;
        bool countPlay = !_statsPlayCounted && sec >= 15.0;
        _statsAccumulatedSeconds = 0;
        _statsPlayCounted = _statsPlayCounted || countPlay;
        _ = Task.Run(() =>
        {
            try { _statsStore.Record(p, t, a, sec, incrementPlayCount: countPlay); }
            catch (Exception ex) { Debug.WriteLine(ex); }
        });
    }

    private async void ShowListeningStatsClicked(object sender, RoutedEventArgs args)
    {
        if (Content.XamlRoot is not { } root) return;
        FlushListeningStats();
        ListeningStatsSummary summary;
        try
        {
            summary = await Task.Run(() => _statsStore.ReadSummary(10));
        }
        catch (Exception ex)
        {
            ShowDriveStatus(InfoBarSeverity.Error, $"Không đọc được thống kê: {ex.Message}");
            return;
        }

        string FormatTotalTime(double secs)
        {
            var ts = TimeSpan.FromSeconds(secs);
            return ts.TotalHours >= 1 ? $"{(int)ts.TotalHours} giờ {ts.Minutes} phút" : $"{Math.Max(0, (int)Math.Round(ts.TotalMinutes))} phút";
        }

        var body = new StackPanel { Spacing = 12, MinWidth = 400 };
        var summaryBar = new Grid { ColumnSpacing = 10 };
        summaryBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        summaryBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        Border MakeStatBox(string label, string value) => new()
        {
            Padding = new Thickness(12, 10, 12, 10),
            CornerRadius = new CornerRadius(10),
            Background = GetThemeBrush("AureliaRailBrush"),
            BorderBrush = GetThemeBrush("AureliaBorderBrush"),
            BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Spacing = 2,
                Children =
                {
                    new TextBlock { Text = label, FontSize = 11.5, Foreground = GetThemeBrush("AureliaMutedBrush") },
                    new TextBlock { Text = value, FontSize = 18, FontWeight = Microsoft.UI.Text.FontWeights.Bold, Foreground = GetThemeBrush("AureliaAccentBrush") }
                }
            }
        };

        var box1 = MakeStatBox("Tổng lượt nghe", $"{summary.TotalPlays:N0} lượt");
        var box2 = MakeStatBox("Thời gian nghe", FormatTotalTime(summary.TotalSeconds));
        Grid.SetColumn(box2, 1);
        summaryBar.Children.Add(box1);
        summaryBar.Children.Add(box2);
        body.Children.Add(summaryBar);

        if (summary.TopTracks.Count == 0)
        {
            body.Children.Add(new TextBlock
            {
                Text = "Chưa có dữ liệu nghe nhạc. Nghe mỗi bài từ 15 giây trở lên để Aurelia tự động thống kê cục bộ (100% offline).",
                Foreground = GetThemeBrush("AureliaMutedBrush"),
                TextWrapping = TextWrapping.Wrap
            });
        }
        else
        {
            body.Children.Add(new TextBlock { Text = "Top bài hát nghe nhiều nhất", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            for (int i = 0; i < summary.TopTracks.Count; i++)
            {
                var row = summary.TopTracks[i];
                var grid = new Grid { ColumnSpacing = 8 };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.Children.Add(new TextBlock { Text = $"{i + 1:D2}", FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas"), Foreground = GetThemeBrush("AureliaAccentBrush"), VerticalAlignment = VerticalAlignment.Center });
                var info = new StackPanel { Spacing = 1 };
                info.Children.Add(new TextBlock { Text = row.Title, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
                info.Children.Add(new TextBlock { Text = row.Artist, FontSize = 11.5, Foreground = GetThemeBrush("AureliaMutedBrush"), TextTrimming = TextTrimming.CharacterEllipsis });
                Grid.SetColumn(info, 1);
                grid.Children.Add(info);
                var meta = new TextBlock { Text = $"{row.PlayCount} lượt · {FormatTotalTime(row.TotalSeconds)}", FontSize = 11.5, Foreground = GetThemeBrush("AureliaMutedBrush"), VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(meta, 2);
                grid.Children.Add(meta);
                body.Children.Add(grid);
            }

            if (summary.TopArtists.Count > 0)
            {
                body.Children.Add(new TextBlock { Text = "Top nghệ sĩ", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 0) });
                foreach (var artist in summary.TopArtists)
                {
                    body.Children.Add(new TextBlock
                    {
                        Text = $"• {artist.Artist} — {artist.PlayCount} lượt ({FormatTotalTime(artist.TotalSeconds)})",
                        FontSize = 12.5,
                        Foreground = GetThemeBrush("AureliaMutedBrush"),
                        TextTrimming = TextTrimming.CharacterEllipsis
                    });
                }
            }
        }

        var dialog = new ContentDialog
        {
            Title = "Thống kê nghe nhạc (Offline)",
            Content = new ScrollViewer { Content = body, MaxHeight = 460 },
            CloseButtonText = "Đóng",
            SecondaryButtonText = summary.TopTracks.Count > 0 ? "Đặt lại thống kê" : "",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = root,
            RequestedTheme = Shell.RequestedTheme
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Secondary)
        {
            await Task.Run(_statsStore.Clear);
            ShowDriveStatus(InfoBarSeverity.Informational, "Đã đặt lại thống kê nghe nhạc.");
        }
    }

    private async void CheckForUpdatesClicked(object sender, RoutedEventArgs args)
    {
        if (Content.XamlRoot is not { } root) return;
        Version current = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 1, 0);
        string currentLabel = $"v{current.Major}.{current.Minor}.{Math.Max(0, current.Build)}";

        var statusText = new TextBlock
        {
            Text = $"Phiên bản hiện tại: {currentLabel}\nĐang kiểm tra bản phát hành mới trên GitHub…",
            TextWrapping = TextWrapping.Wrap
        };
        string? releaseUrl = "https://github.com/DatBui1826/Aurelia/releases";

        var dialog = new ContentDialog
        {
            Title = "Kiểm tra bản cập nhật Aurelia",
            Content = new ScrollViewer { Content = statusText, MaxHeight = 360, MinWidth = 360 },
            PrimaryButtonText = "Mở trang Releases",
            CloseButtonText = "Đóng",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = root,
            RequestedTheme = Shell.RequestedTheme
        };

        dialog.Opened += async (_, _) =>
        {
            try
            {
                using var response = await UpdateHttp.GetAsync("https://api.github.com/repos/DatBui1826/Aurelia/releases/latest");
                if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
                {
                    statusText.Text = $"Phiên bản hiện tại: {currentLabel}\nChưa có bản Release chính thức nào được đăng trên GitHub.";
                    return;
                }
                response.EnsureSuccessStatusCode();
                var latest = await response.Content.ReadFromJsonAsync<GitHubReleaseInfo>();
                if (latest is null || string.IsNullOrWhiteSpace(latest.TagName))
                {
                    statusText.Text = $"Phiên bản hiện tại: {currentLabel}\nKhông đọc được thông tin bản phát hành.";
                    return;
                }
                if (!string.IsNullOrWhiteSpace(latest.HtmlUrl)) releaseUrl = latest.HtmlUrl;
                bool hasNewer = TryParseReleaseVersion(latest.TagName, out var latestVer) && latestVer > new Version(current.Major, current.Minor, Math.Max(0, current.Build));
                string notes = string.IsNullOrWhiteSpace(latest.Body) ? "" : "\n\n" + latest.Body.Trim();
                statusText.Text = hasNewer
                    ? $"Có bản mới: {latest.TagName} (bạn đang dùng {currentLabel}){notes}"
                    : $"Bạn đang dùng phiên bản mới nhất ({currentLabel} · mới nhất trên GitHub: {latest.TagName}).";
            }
            catch (Exception ex)
            {
                statusText.Text = $"Phiên bản hiện tại: {currentLabel}\nKhông kết nối được tới GitHub Releases ({ex.Message}).";
            }
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary && !string.IsNullOrWhiteSpace(releaseUrl))
        {
            Process.Start(new ProcessStartInfo(releaseUrl) { UseShellExecute = true });
        }
    }

    internal static bool TryParseReleaseVersion(string tag, out Version version)
    {
        string cleaned = tag.Trim().TrimStart('v', 'V').Split('-')[0];
        return Version.TryParse(cleaned, out version!);
    }
}
