using System.Text.Json;
using Aurelia.App.Drive;
using Aurelia.Audio;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Aurelia.App;

public sealed partial class MainWindow
{
    private readonly LrclibClient _lyricsClient = new();

    private sealed record ManualLyricsItem(LyricsCandidate Candidate)
    {
        public bool HasSynced => LrclibClient.HasTimedWords(Candidate.SyncedLyrics);
        public string DisplayLabel
        {
            get
            {
                string badge = HasSynced ? "[Đồng bộ · Karaoke]" : "[Lời thường]";
                string duration = Candidate.DurationSeconds > 0 ? $" · {FormatTime(TimeSpan.FromSeconds(Candidate.DurationSeconds))}" : "";
                return $"{badge} {Candidate.Title} — {Candidate.Artist}{duration}";
            }
        }
    }

    private async void SearchLyricsOnlineClicked(object sender, RoutedEventArgs args)
    {
        if (!CanEditLyrics || _visibleLyricsTrack is not { } track || Content.XamlRoot is not { } root)
        {
            return;
        }

        string initialTitle = NowTitle.Text;
        string initialArtist = NowArtist.Text.Split('·')[0].Trim();
        var titleBox = new TextBox { Header = "Tên bài hát", Text = initialTitle, PlaceholderText = "Ví dụ: Ghệ Đẹp" };
        var artistBox = new TextBox { Header = "Nghệ sĩ (tùy chọn)", Text = initialArtist, PlaceholderText = "Bỏ trống nếu muốn tìm rộng hơn" };
        var statusText = new TextBlock { Text = "Nhấn Tìm để tra cứu bản lời đồng bộ trên LRCLIB.", TextWrapping = TextWrapping.Wrap };
        var resultsList = new ListView { MaxHeight = 240, SelectionMode = ListViewSelectionMode.Single, DisplayMemberPath = nameof(ManualLyricsItem.DisplayLabel) };
        var searchButton = new Button { Content = "Tìm trên LRCLIB", HorizontalAlignment = HorizontalAlignment.Left };

        CancellationTokenSource? searchCts = null;
        async Task RunSearchAsync()
        {
            string qTitle = titleBox.Text.Trim();
            if (qTitle.Length == 0)
            {
                statusText.Text = "Hãy nhập tên bài hát.";
                return;
            }
            searchCts?.Cancel();
            searchCts = new CancellationTokenSource();
            var token = searchCts.Token;
            searchButton.IsEnabled = false;
            statusText.Text = "Đang tìm trên LRCLIB…";
            resultsList.ItemsSource = null;
            try
            {
                string qArtist = artistBox.Text.Trim();
                var query = new LyricsQuery(qTitle, qArtist);
                var candidates = await _lyricsClient.SearchAsync(query, token);
                var items = candidates
                    .Where(c => LrclibClient.HasTimedWords(c.SyncedLyrics))
                    .Select(c => new ManualLyricsItem(c))
                    .ToArray();
                resultsList.ItemsSource = items;
                if (items.Length > 0)
                {
                    resultsList.SelectedIndex = 0;
                    statusText.Text = $"Tìm thấy {items.Length} bản lời đồng bộ. Chọn 1 bản rồi bấm Áp dụng.";
                }
                else
                {
                    statusText.Text = "Không tìm thấy bản lời đồng bộ (.lrc). Hãy thử rút gọn tên bài (bỏ Remix/feat) hoặc xóa tên nghệ sĩ.";
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                statusText.Text = $"Lỗi tìm kiếm LRCLIB: {error.Message}";
            }
            finally
            {
                searchButton.IsEnabled = true;
            }
        }

        searchButton.Click += async (_, _) => await RunSearchAsync();

        var body = new StackPanel { Spacing = 10, MinWidth = 380 };
        body.Children.Add(titleBox);
        body.Children.Add(artistBox);
        body.Children.Add(searchButton);
        body.Children.Add(statusText);
        body.Children.Add(resultsList);

        var dialog = new ContentDialog
        {
            Title = "Tìm lại lời trên LRCLIB",
            Content = body,
            PrimaryButtonText = "Áp dụng",
            CloseButtonText = "Đóng",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = root,
            RequestedTheme = Shell.RequestedTheme
        };
        dialog.Closed += (_, _) => searchCts?.Cancel();
        dialog.Opened += async (_, _) => await RunSearchAsync();

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary && resultsList.SelectedItem is ManualLyricsItem picked &&
            picked.Candidate.SyncedLyrics is { } syncedText && IsCurrentLyricsTrack(track))
        {
            try
            {
                var parsed = ParseLrc(syncedText);
                await Task.Run(() => _lyricsStore.SaveText(track.Key, syncedText));
                SetLyrics(parsed, _lyricsOffset, "Lời đồng bộ · LRCLIB (đã chọn)");
            }
            catch (Exception error)
            {
                ShowLyricsStatus(LyricsError(error));
            }
        }
    }

    private sealed class LyricsPrefetch(LyricsQuery query, CancellationTokenSource cancellation,
        Task<IReadOnlyList<LyricsCandidate>?> candidates) : IDisposable
    {
        private CancellationTokenSource? _cancellation = cancellation;

        public LyricsQuery Query { get; } = query;
        public Task<IReadOnlyList<LyricsCandidate>?> Candidates { get; } = candidates;

        public void Dispose()
        {
            using var source = Interlocked.Exchange(ref _cancellation, null);
            source?.Cancel();
        }
    }

    private LyricsPrefetch? StartLyricsPrefetch(DriveTrack track, string key, CancellationToken cancellationToken)
    {
        if (LyricsQuery.FromFileName(track.Name) is not { } query)
        {
            return null;
        }

        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        CancellationToken token = cancellation.Token;
        return new LyricsPrefetch(query, cancellation, Task.Run(async () =>
        {
            try
            {
                if (_lyricsStore.Read(key).Text is not null || _lyricsStore.ReadOnline(key, track.Revision) is not null)
                {
                    return null;
                }

                return await _lyricsClient.SearchAsync(query, token).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException or
                                               JsonException or IOException or Microsoft.Data.Sqlite.SqliteException)
            {
                // Playback can still search with the verified tags after the download.
                return null;
            }
        }));
    }

    private async Task<OnlineLyrics?> FindOnlineLyricsAsync(LyricsTrack track, LyricsQuery? query, TimeSpan duration,
        CancellationToken cancellationToken, bool retryOnline)
    {
        if (query is null || duration <= TimeSpan.Zero)
        {
            return null;
        }

        LyricsCandidate? result = null;
        if (!retryOnline && track.Prefetch is { } prefetch && await prefetch.Candidates.WaitAsync(cancellationToken) is { } early)
        {
            result = LrclibClient.Match(query, duration, early);
            if (result is not null || prefetch.Query == query)
            {
                return ToOnlineLyrics(result);
            }
        }

        var candidates = await _lyricsClient.SearchAsync(query, cancellationToken);
        result = LrclibClient.Match(query, duration, candidates);
        return ToOnlineLyrics(result);
    }

    private static OnlineLyrics? ToOnlineLyrics(LyricsCandidate? candidate)
    {
        if (candidate is null)
        {
            return null;
        }

        string? synced = LrclibClient.HasTimedWords(candidate.SyncedLyrics) ? candidate.SyncedLyrics : null;
        string? plain = string.IsNullOrWhiteSpace(candidate.PlainLyrics) ? null : candidate.PlainLyrics.Trim();
        return candidate.Instrumental || synced is not null || plain is not null
            ? new OnlineLyrics(synced, plain, candidate.Instrumental) : null;
    }
}
