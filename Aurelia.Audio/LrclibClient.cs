using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Aurelia.Audio;

public sealed record LyricsQuery(string Title, string Artist, string? Album = null)
{
    public static LyricsQuery? FromFileName(string fileName)
    {
        string name = Path.GetFileNameWithoutExtension(fileName);
        string[] parts = name.Split(" - ", 3, StringSplitOptions.TrimEntries);
        if (parts.Length == 3 && int.TryParse(parts[0], out _))
        {
            return Create(parts[1], parts[2]);
        }

        int separator = name.LastIndexOf(" - ", StringComparison.Ordinal);
        return separator < 0 ? null : Create(name[..separator], name[(separator + 3)..]);
    }

    private static LyricsQuery? Create(string title, string artist) =>
        string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(artist) || int.TryParse(title, out _)
            ? null : new LyricsQuery(title.Trim(), artist.Trim());
}

public sealed record LyricsCandidate(
    [property: JsonPropertyName("trackName")] string Title,
    [property: JsonPropertyName("artistName")] string Artist,
    [property: JsonPropertyName("albumName")] string? Album,
    [property: JsonPropertyName("duration")] double DurationSeconds,
    bool Instrumental, string? PlainLyrics, string? SyncedLyrics);

public sealed partial class LrclibClient
{
    private static readonly HttpClient Http = CreateHttpClient();
    private static long _retryAfterTicks;

    public async Task<IReadOnlyList<LyricsCandidate>> SearchAsync(LyricsQuery query, CancellationToken cancellationToken)
    {
        if (query.Title.Length > 300 || query.Artist.Length > 300 || query.Album is { Length: > 300 })
        {
            return [];
        }

        if (DateTimeOffset.UtcNow.UtcTicks < Interlocked.Read(ref _retryAfterTicks))
        {
            throw new HttpRequestException("LRCLIB is rate limiting requests.", null, HttpStatusCode.TooManyRequests);
        }

        string artist = Artists(query.Artist).FirstOrDefault() ?? query.Artist;
        string path = $"api/search?track_name={Uri.EscapeDataString(query.Title)}&artist_name={Uri.EscapeDataString(artist)}";
        if (!string.IsNullOrWhiteSpace(query.Album))
        {
            path += "&album_name=" + Uri.EscapeDataString(query.Album);
        }

        using var response = await Http.GetAsync(path, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            var retry = response.Headers.RetryAfter;
            long until = (retry?.Date ?? now + (retry?.Delta ?? TimeSpan.FromMinutes(1))).UtcTicks;
            long previous;
            do
            {
                previous = Interlocked.Read(ref _retryAfterTicks);
            } while (until > previous && Interlocked.CompareExchange(ref _retryAfterTicks, until, previous) != previous);
        }

        response.EnsureSuccessStatusCode();
        var results = await response.Content.ReadFromJsonAsync<LyricsCandidate[]>(cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        return results ?? [];
    }

    public static LyricsCandidate? Match(LyricsQuery query, TimeSpan duration, IEnumerable<LyricsCandidate> candidates)
    {
        if (duration <= TimeSpan.Zero)
        {
            return null;
        }

        string title = Normalize(query.Title);
        string album = Normalize(query.Album);
        var artists = Artists(query.Artist).Select(Normalize).ToArray();
        if (title.Length == 0 || artists.Length == 0)
        {
            return null;
        }

        var matches = candidates.Where(candidate => candidate is not null &&
                Math.Abs(candidate.DurationSeconds - duration.TotalSeconds) <= 2 &&
                Normalize(candidate.Title) == title && SameArtists(artists, candidate.Artist) &&
                (album.Length == 0 || string.IsNullOrWhiteSpace(candidate.Album) || Normalize(candidate.Album) == album))
            .Select(candidate => (Candidate: candidate, AlbumMatched: album.Length > 0 && Normalize(candidate.Album) == album,
                Synced: HasTimedWords(candidate.SyncedLyrics), Distance: Math.Abs(candidate.DurationSeconds - duration.TotalSeconds)))
            .Where(match => match.Candidate.Instrumental || match.Synced || !string.IsNullOrWhiteSpace(match.Candidate.PlainLyrics))
            .OrderByDescending(match => match.AlbumMatched).ThenByDescending(match => match.Synced)
            .ThenBy(match => match.Distance).ToArray();
        if (matches.Length == 0)
        {
            return null;
        }

        var best = matches[0];
        bool ambiguous = matches.Skip(1).Any(match => match.AlbumMatched == best.AlbumMatched &&
            match.Synced == best.Synced && match.Distance - best.Distance < 1 &&
            (match.Candidate.Instrumental != best.Candidate.Instrumental ||
                Normalize(best.Synced ? match.Candidate.SyncedLyrics : match.Candidate.PlainLyrics) !=
                Normalize(best.Synced ? best.Candidate.SyncedLyrics : best.Candidate.PlainLyrics)));
        return ambiguous ? null : best.Candidate;
    }

    public static LyricsCandidate? MatchFlexible(LyricsQuery query, TimeSpan duration, IEnumerable<LyricsCandidate> candidates)
    {
        if (duration <= TimeSpan.Zero) return null;
        string cleanTitle = Normalize(StripTitleDecorators(query.Title));
        string rawTitle = Normalize(query.Title);
        var artists = Artists(query.Artist).Select(Normalize).Where(a => a.Length > 0).ToHashSet(StringComparer.Ordinal);
        if (cleanTitle.Length == 0) return null;

        var matches = candidates
            .Where(c => c is not null && !c.Instrumental &&
                (HasTimedWords(c.SyncedLyrics) || !string.IsNullOrWhiteSpace(c.PlainLyrics)) &&
                Math.Abs(c.DurationSeconds - duration.TotalSeconds) <= 8)
            .Select(c =>
            {
                string candRaw = Normalize(c.Title);
                string candClean = Normalize(StripTitleDecorators(c.Title));
                bool titleMatch = candRaw == rawTitle || candClean == cleanTitle;
                var candArtists = Artists(c.Artist).Select(Normalize).ToArray();
                bool artistOverlap = artists.Count == 0 || candArtists.Any(a => artists.Contains(a));
                bool synced = HasTimedWords(c.SyncedLyrics);
                double dist = Math.Abs(c.DurationSeconds - duration.TotalSeconds);
                return (Candidate: c, TitleMatch: titleMatch, ArtistOverlap: artistOverlap, Synced: synced, Distance: dist);
            })
            .Where(m => m.TitleMatch && m.ArtistOverlap)
            .OrderByDescending(m => m.Synced)
            .ThenBy(m => m.Distance)
            .ToArray();

        return matches.Length > 0 ? matches[0].Candidate : null;
    }

    public static string StripTitleDecorators(string title)
    {
        if (string.IsNullOrWhiteSpace(title)) return "";
        string cleaned = TitleDecoratorPattern().Replace(title, " ");
        cleaned = TrailingRemixPattern().Replace(cleaned, "");
        return cleaned.Trim();
    }

    public static bool HasTimedWords(string? text) => !string.IsNullOrWhiteSpace(text) &&
        LrcLyrics.Parse(text).Lines.Any(line => line.Text.Length > 0);

    private static bool SameArtists(string[] expected, string? artist)
    {
        var actual = Artists(artist).Select(Normalize).ToArray();
        return actual.Length > 0 && expected[0] == actual[0] &&
            (expected.Length == 1 || actual.Length == 1 || expected.ToHashSet(StringComparer.Ordinal).SetEquals(actual));
    }

    private static string[] Artists(string? artist) => ArtistSeparator().Split(artist ?? "")
        .Select(part => part.Trim()).Where(part => Normalize(part).Length > 0).ToArray();

    private static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "";
        }

        string normalized = text.Normalize(NormalizationForm.FormC).ToLowerInvariant();
        return string.Join(' ', WordSeparator().Split(normalized).Where(word => word.Length > 0));
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        {
            BaseAddress = new Uri("https://lrclib.net/"),
            Timeout = TimeSpan.FromSeconds(8),
            MaxResponseContentBufferSize = 4 * 1024 * 1024
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Aurelia/0.1 (+https://github.com/DatBui1826/Aurelia)");
        return client;
    }

    [GeneratedRegex(@"\s*[,;]\s*|\s+(?:feat(?:uring)?\.?|ft\.?)\s+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ArtistSeparator();

    [GeneratedRegex(@"[^\p{L}\p{M}\p{Nd}]+", RegexOptions.CultureInvariant)]
    private static partial Regex WordSeparator();

    [GeneratedRegex(@"[\(\[][^\)\]]*(?:feat\.?|ft\.?|remix|remaster(?:ed)?|live|version|ver\.?|edit|mix|official|audio|mv|prod\.?)[^\)\]]*[\)\]]",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TitleDecoratorPattern();

    [GeneratedRegex(@"\s*[-–—]\s*(?:remix|remaster(?:ed)?|live|radio\s+edit|acoustic|extended|instrumental)\b.*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TrailingRemixPattern();
}
