namespace Aurelia.App;

internal sealed record AudioFileTags(string? Title, string? Artist, string? Album, string? AlbumArtist = null,
    uint DiscNumber = 0, uint TrackNumber = 0)
{
    public bool IsEmpty => Title is null && Artist is null && Album is null && AlbumArtist is null;

    public static bool IsReadError(Exception exception) => exception is IOException or UnauthorizedAccessException or
        TagLib.CorruptFileException or TagLib.UnsupportedFormatException or ArgumentOutOfRangeException;

    public static AudioFileTags FromTag(TagLib.Tag tag)
    {
        return new AudioFileTags(Clean(tag.Title), JoinArtists(tag.Performers), Clean(tag.Album),
            JoinArtists(tag.AlbumArtists), tag.Disc, tag.Track);
    }

    private static string? JoinArtists(string[] values) => Clean(string.Join(", ", values.Select(Clean).OfType<string>()));

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
