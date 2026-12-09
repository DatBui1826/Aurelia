using System.Text.Json;
using Aurelia.App.Drive;
using Aurelia.Audio;

namespace Aurelia.App;

public sealed partial class MainWindow
{
    private readonly LrclibClient _lyricsClient = new();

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
