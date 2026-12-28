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
                    .Where(c => LrclibClient.HasTimedWords(c.SyncedLyrics) || !string.IsNullOrWhiteSpace(c.PlainLyrics))
                    .OrderByDescending(c => LrclibClient.HasTimedWords(c.SyncedLyrics))
                    .Select(c => new ManualLyricsItem(c))
                    .ToArray();
                resultsList.ItemsSource = items;
                if (items.Length > 0)
                {
                    resultsList.SelectedIndex = 0;
                    statusText.Text = $"Tìm thấy {items.Length} bản lời. Chọn 1 bản rồi bấm Áp dụng.";
                }
                else
                {
                    statusText.Text = "Không tìm thấy lời trên LRCLIB. Hãy thử rút gọn tên bài (bỏ Remix/feat) hoặc xóa tên nghệ sĩ.";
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
        if (result == ContentDialogResult.Primary && resultsList.SelectedItem is ManualLyricsItem picked && IsCurrentLyricsTrack(track))
        {
            try
            {
                if (picked.Candidate.SyncedLyrics is { } syncedText && LrclibClient.HasTimedWords(syncedText))
                {
                    var parsed = ParseLrc(syncedText);
                    await Task.Run(() => _lyricsStore.SaveText(track.Key, syncedText));
                    SetLyrics(parsed, _lyricsOffset, "Lời đồng bộ · LRCLIB (đã chọn)");
                }
                else if (!string.IsNullOrWhiteSpace(picked.Candidate.PlainLyrics))
                {
                    SetLyrics(null, _lyricsOffset, "Lời thường · LRCLIB (đã chọn)", picked.Candidate.PlainLyrics);
                }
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

    private CancellationTokenSource? _nextLyricsPrefetchCts;
    private string? _lastPrefetchedLyricsPath;

    private void PrefetchNextLocalTrackLyrics()
    {
        if (_closing || _localQueue?.Peek(previous: false) is not { } nextTrack) return;
        if (string.Equals(_lastPrefetchedLyricsPath, nextTrack.Path, StringComparison.OrdinalIgnoreCase)) return;
        if (!File.Exists(nextTrack.Path)) return;
        _lastPrefetchedLyricsPath = nextTrack.Path;

        _nextLyricsPrefetchCts?.Cancel();
        _nextLyricsPrefetchCts?.Dispose();
        var cts = new CancellationTokenSource();
        _nextLyricsPrefetchCts = cts;
        CancellationToken token = cts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                var track = LyricsTrack.ForLocalFile(nextTrack.Path);
                if (track.Sidecar is { } sidecar && File.Exists(sidecar)) return;
                if (_lyricsStore.Read(track.Key).Text is not null) return;
                string revision = track.Revision();
                if (_lyricsStore.ReadOnline(track.Key, revision) is not null) return;

                var metadata = LyricsFileMetadata.Read(track.AudioPath, track.Name);
                if (metadata.Embedded?.Timed is not null || metadata.Query is not { } query) return;

                TimeSpan duration;
                using (var f = TagLib.File.Create(track.AudioPath, TagLib.ReadStyle.Average))
                {
                    duration = f.Properties.Duration;
                }
                if (duration <= TimeSpan.Zero) return;

                var online = await FindOnlineLyricsAsync(track, query, duration, token, retryOnline: false).ConfigureAwait(false);
                if (online is not null && !token.IsCancellationRequested)
                {
                    _lyricsStore.SaveOnline(track.Key, revision, online);
                }
            }
            catch
            {
                // Background prefetch is strictly best-effort.
            }
        }, token);
    }

    private async Task<OnlineLyrics?> FindOnlineLyricsAsync(LyricsTrack track, LyricsQuery? query, TimeSpan duration,
        CancellationToken cancellationToken, bool retryOnline)
    {
        if (query is null || duration <= TimeSpan.Zero)
        {
            return null;
        }

        LyricsCandidate? best = null;
        if (!retryOnline && track.Prefetch is { } prefetch && await prefetch.Candidates.WaitAsync(cancellationToken) is { } early)
        {
            best = LrclibClient.Match(query, duration, early) ?? LrclibClient.MatchFlexible(query, duration, early);
            if (best is not null && LrclibClient.HasTimedWords(best.SyncedLyrics))
            {
                return ToOnlineLyrics(best);
            }
        }

        var candidates = await _lyricsClient.SearchAsync(query, cancellationToken);
        best = LrclibClient.Match(query, duration, candidates) ?? LrclibClient.MatchFlexible(query, duration, candidates) ?? best;
        if (best is not null && LrclibClient.HasTimedWords(best.SyncedLyrics))
        {
            return ToOnlineLyrics(best);
        }

        // Broaden search: drop album and strip Remix/feat decorators to find synced LRC more reliably.
        string stripped = LrclibClient.StripTitleDecorators(query.Title);
        bool worthRetry = !string.IsNullOrWhiteSpace(query.Album) ||
            (!string.IsNullOrWhiteSpace(stripped) && !string.Equals(stripped, query.Title, StringComparison.OrdinalIgnoreCase));
        if (worthRetry)
        {
            var broaderQuery = new LyricsQuery(string.IsNullOrWhiteSpace(stripped) ? query.Title : stripped, query.Artist, Album: null);
            var broaderCandidates = await _lyricsClient.SearchAsync(broaderQuery, cancellationToken);
            var broaderMatch = LrclibClient.Match(broaderQuery, duration, broaderCandidates)
                ?? LrclibClient.MatchFlexible(broaderQuery, duration, broaderCandidates);
            if (broaderMatch is not null &&
                (LrclibClient.HasTimedWords(broaderMatch.SyncedLyrics) || best is null))
            {
                best = broaderMatch;
            }
        }

        return ToOnlineLyrics(best);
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
