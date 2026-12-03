using System.Globalization;
using System.Text;

namespace Aurelia.App.Drive;

internal sealed class DriveLibraryFilter(IReadOnlyList<DriveLibraryEntry> tracks)
{
    private readonly (DriveLibraryEntry Row, string SearchText)[] _entries = tracks
        .Select(row => (row, SearchKey(row.Tags is null ? row.FileName : $"{row.FileName} {row.Label}"))).ToArray();

    public int Count => tracks.Count;

    public DriveLibraryEntry? Find(DriveTrackId id) => tracks.FirstOrDefault(row => row.Track.Id == id);

    public IReadOnlyList<DriveLibraryEntry> Apply(string query, IReadOnlySet<DriveTrackId>? pinned = null)
    {
        string[] terms = SearchKey(query).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (terms.Length == 0 && pinned is null)
        {
            return tracks;
        }

        return _entries.Where(entry => (pinned is null || pinned.Contains(entry.Row.Track.Id)) &&
            terms.All(term => entry.SearchText.Contains(term, StringComparison.Ordinal)))
            .Select(entry => entry.Row).ToArray();
    }

    private static string SearchKey(string text)
    {
        string decomposed;
        try
        {
            decomposed = text.Normalize(NormalizationForm.FormD);
        }
        catch (ArgumentException)
        {
            // A search edit can contain a partial UTF-16 surrogate. Rune enumeration tolerates it.
            decomposed = text;
        }

        var key = new StringBuilder(decomposed.Length);
        foreach (Rune rune in decomposed.EnumerateRunes())
        {
            if (Rune.GetUnicodeCategory(rune) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            Rune lower = rune.Value is 'Đ' or 'đ' ? new Rune('d') : Rune.ToLowerInvariant(rune);
            if (lower.IsBmp)
            {
                key.Append((char)lower.Value);
            }
            else
            {
                key.Append(lower.ToString());
            }
        }
        return key.ToString();
    }
}
