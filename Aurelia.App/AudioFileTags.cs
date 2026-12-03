namespace Aurelia.App;

internal sealed record AudioFileTags(string? Title, string? Artist, string? Album)
{
    public bool IsEmpty => Title is null && Artist is null && Album is null;

    public static bool IsReadError(Exception exception) => exception is IOException or UnauthorizedAccessException or
        TagLib.CorruptFileException or TagLib.UnsupportedFormatException or ArgumentOutOfRangeException;

    public static AudioFileTags FromTag(TagLib.Tag tag)
    {
        var artists = tag.Performers.Select(Clean).OfType<string>();
        return new AudioFileTags(Clean(tag.Title), Clean(string.Join(", ", artists)), Clean(tag.Album));
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
