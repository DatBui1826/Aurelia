using System.Text.RegularExpressions;
using Aurelia.Audio;
using TagLib.Ogg;

namespace Aurelia.App;

internal sealed record EmbeddedLyrics(LrcLyrics? Timed, string? Plain);

internal readonly partial record struct LyricsFileMetadata(LyricsQuery? Query, EmbeddedLyrics? Embedded)
{
    private const string SyncedField = "SYNCEDLYRICS";
    private static readonly string[] LyricsFields = [SyncedField, "LYRICS", "UNSYNCEDLYRICS"];

    public static LyricsFileMetadata Read(string audioPath, string name)
    {
        var fallback = LyricsQuery.FromFileName(name);
        try
        {
            using var audio = TagLib.File.Create(audioPath, TagLib.ReadStyle.None);
            var tags = audio.Tag;
            string artists = string.Join(", ", tags.Performers.Where(value => !string.IsNullOrWhiteSpace(value))).Trim();
            string? title = string.IsNullOrWhiteSpace(tags.Title) ? fallback?.Title : tags.Title.Trim();
            string? artist = artists.Length == 0 ? fallback?.Artist : artists;
            var query = title is not null && artist is not null
                ? new LyricsQuery(title, artist, string.IsNullOrWhiteSpace(tags.Album) ? null : tags.Album.Trim())
                : fallback;
            var embedded = audio is TagLib.Flac.File && audio.GetTag(TagLib.TagTypes.Xiph, false) is XiphComment comment
                ? ReadEmbedded(comment) : null;
            return new LyricsFileMetadata(query, embedded);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                           TagLib.CorruptFileException or TagLib.UnsupportedFormatException)
        {
            return new LyricsFileMetadata(fallback, null);
        }
    }

    private static EmbeddedLyrics? ReadEmbedded(XiphComment comment)
    {
        string? plain = null;
        string? plainInSyncedField = null;
        foreach (string field in LyricsFields)
        {
            string[] values = comment.GetField(field);
            if (values.Length == 0 || values.Sum(value => (long)value.Length + 1) > 1_048_576)
            {
                continue;
            }

            string text = string.Join('\n', values);
            LrcLyrics timed = LrcLyrics.Parse(text);
            if (timed.Lines.Any(line => line.Text.Length > 0))
            {
                return new EmbeddedLyrics(timed, null);
            }

            string untimed = LrcControlLine().Replace(text.ReplaceLineEndings("\n"), "").Trim();
            if (untimed.Length == 0)
            {
                continue;
            }

            if (field == SyncedField)
            {
                plainInSyncedField = untimed;
            }
            else
            {
                plain ??= untimed;
            }
        }

        plain ??= plainInSyncedField;
        return plain is null ? null : new EmbeddedLyrics(null, plain);
    }

    [GeneratedRegex(@"^[\t \uFEFF]*\[(?:[0-9]+|al|ar|au|by|length|offset|re|ti|ve):[^\n]*(?:\n|$)",
        RegexOptions.Multiline | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex LrcControlLine();
}
