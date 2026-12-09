using System.Text;

namespace Aurelia.App;

internal sealed record AudioFileTags(string? Title, string? Artist, string? Album, string? AlbumArtist = null,
    uint DiscNumber = 0, uint TrackNumber = 0, string? GenreTags = null)
{
    private const char GenreSeparator = '\u001f';
    public bool IsEmpty => Title is null && Artist is null && Album is null && AlbumArtist is null && GenreTags is null;
    public IEnumerable<string> Genres => GenreTags?.Split(GenreSeparator, StringSplitOptions.RemoveEmptyEntries) ?? [];

    public static bool IsReadError(Exception exception) => exception is IOException or UnauthorizedAccessException or
        TagLib.CorruptFileException or TagLib.UnsupportedFormatException or ArgumentOutOfRangeException;

    public static AudioFileTags FromTag(TagLib.Tag tag)
    {
        return new AudioFileTags(Clean(tag.Title), JoinArtists(tag.Performers), Clean(tag.Album),
            JoinArtists(tag.AlbumArtists), tag.Disc, tag.Track, JoinGenres(tag.Genres));
    }

    private static string? JoinGenres(string[] values) => Clean(string.Join(GenreSeparator, values.Select(Clean).OfType<string>()
        .Where(genre => genre.Length <= 96 && !genre.Any(char.IsControl)).Select(genre => genre.Normalize(NormalizationForm.FormC))
        .Distinct(StringComparer.OrdinalIgnoreCase).Take(8)));

    private static string? JoinArtists(string[] values) => Clean(string.Join(", ", values.Select(Clean).OfType<string>()));

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
