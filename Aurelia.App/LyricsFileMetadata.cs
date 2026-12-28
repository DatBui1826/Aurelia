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
            var tags = AudioFileTags.FromTag(audio.Tag);
            string? title = tags.Title ?? fallback?.Title;
            string? artist = tags.Artist ?? fallback?.Artist;
            var query = title is not null && artist is not null
                ? new LyricsQuery(title, artist, tags.Album)
                : fallback;
            var embedded = audio is TagLib.Flac.File && audio.GetTag(TagLib.TagTypes.Xiph, false) is XiphComment comment
                ? ReadEmbedded(comment)
                : ReadGenericEmbedded(audio.Tag.Lyrics);
            return new LyricsFileMetadata(query, embedded);
        }
        catch (Exception exception) when (AudioFileTags.IsReadError(exception))
        {
            return new LyricsFileMetadata(fallback, null);
        }
    }

    private static EmbeddedLyrics? ReadGenericEmbedded(string? rawLyrics)
    {
        if (string.IsNullOrWhiteSpace(rawLyrics) || rawLyrics.Length > 1_048_576) return null;
        LrcLyrics timed = LrcLyrics.Parse(rawLyrics);
        if (timed.Lines.Any(line => line.Text.Length > 0))
        {
            return new EmbeddedLyrics(timed, null);
        }
        string untimed = LrcControlLine().Replace(rawLyrics.ReplaceLineEndings("\n"), "").Trim();
        return untimed.Length == 0 ? null : new EmbeddedLyrics(null, untimed);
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
