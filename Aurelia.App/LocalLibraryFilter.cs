using System.Text;
using Aurelia.App.Drive;

namespace Aurelia.App;

internal enum LocalLibrarySort
{
    Recent = 0,
    NameAsc = 1,
    ModifiedNewest = 2,
    ModifiedOldest = 3,
    QualityDesc = 4
}

internal sealed record LocalLibraryCard(
    string Title,
    string Subtitle,
    IReadOnlyList<LocalFolderTrack> Rows,
    string? AlbumKey = null,
    string? ArtistKey = null)
{
    public string Label => $"{Title} · {Subtitle}";
    public LocalFolderTrack? CoverTrack => Rows.Count > 0 ? Rows[0] : null;
    public string CoverQuality => CoverTrack?.DisplayQuality ?? "";
}

internal static class LocalLibraryFilter
{
    public static string NormalizeKey(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "" : value.Trim().Normalize(NormalizationForm.FormC).ToUpperInvariant();

    public static string AlbumKeyOf(LocalFolderTrack track) =>
        string.IsNullOrWhiteSpace(track.Album)
            ? ""
            : $"{NormalizeKey(track.Album)}\u001f{NormalizeKey(track.AlbumArtist ?? track.Artist)}";

    public static string ArtistKeyOf(LocalFolderTrack track) =>
        NormalizeKey(track.Artist ?? track.AlbumArtist);

    public static string SubfolderOf(LocalFolderTrack track)
    {
        if (string.IsNullOrWhiteSpace(track.RelativePath)) return "";
        int sep = track.RelativePath.IndexOfAny(['\\', '/']);
        return sep > 0 ? track.RelativePath[..sep].Trim() : "";
    }

    public static string[] ListSubfolders(IReadOnlyList<LocalFolderTrack> tracks) =>
        tracks.Select(SubfolderOf)
            .Where(name => name.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();

    public static LocalFolderTrack[] Apply(
        IReadOnlyList<LocalFolderTrack> tracks,
        string query = "",
        bool hiResOnly = false,
        LocalLibrarySort sort = LocalLibrarySort.Recent,
        IReadOnlyList<string>? recentPaths = null,
        string? albumKey = null,
        string? artistKey = null,
        string? subfolder = null)
    {
        string[] terms = DriveLibraryFilter.SearchKey(query)
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

        IEnumerable<LocalFolderTrack> filtered = tracks;
        if (subfolder is not null)
        {
            filtered = filtered.Where(t => string.Equals(SubfolderOf(t), subfolder, StringComparison.OrdinalIgnoreCase));
        }
        if (hiResOnly)
        {
            filtered = filtered.Where(t => t.IsHiRes);
        }
        if (albumKey is not null)
        {
            filtered = filtered.Where(t => string.Equals(AlbumKeyOf(t), albumKey, StringComparison.Ordinal));
        }
        if (artistKey is not null)
        {
            filtered = filtered.Where(t => string.Equals(ArtistKeyOf(t), artistKey, StringComparison.Ordinal));
        }
        if (terms.Length > 0)
        {
            filtered = filtered.Where(t =>
            {
                string haystack = DriveLibraryFilter.SearchKey($"{t.DisplayTitle} {t.Artist} {t.Album} {t.AlbumArtist} {t.Name}");
                return terms.All(term => haystack.Contains(term, StringComparison.Ordinal));
            });
        }

        if (albumKey is not null && sort == LocalLibrarySort.Recent)
        {
            return filtered
                .OrderBy(t => t.TrackNumber == 0)
                .ThenBy(t => t.TrackNumber == 0 ? 1U : Math.Max(1U, t.DiscNumber))
                .ThenBy(t => t.TrackNumber)
                .ThenBy(t => t.DisplayTitle, StringComparer.CurrentCultureIgnoreCase)
                .ToArray();
        }

        return sort switch
        {
            LocalLibrarySort.NameAsc => filtered
                .OrderBy(t => t.DisplayTitle, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(t => t.RelativePath, StringComparer.OrdinalIgnoreCase)
                .ToArray(),
            LocalLibrarySort.ModifiedNewest => filtered
                .OrderByDescending(t => t.LastWriteTimeUtc)
                .ThenBy(t => t.DisplayTitle, StringComparer.CurrentCultureIgnoreCase)
                .ToArray(),
            LocalLibrarySort.ModifiedOldest => filtered
                .OrderBy(t => t.LastWriteTimeUtc)
                .ThenBy(t => t.DisplayTitle, StringComparer.CurrentCultureIgnoreCase)
                .ToArray(),
            LocalLibrarySort.QualityDesc => filtered
                .OrderByDescending(t => t.BitsPerSample)
                .ThenByDescending(t => t.SampleRate)
                .ThenBy(t => t.DisplayTitle, StringComparer.CurrentCultureIgnoreCase)
                .ToArray(),
            _ when recentPaths is { Count: > 0 } => filtered
                .OrderBy(t =>
                {
                    int idx = IndexOfPath(recentPaths, t.Path);
                    return idx < 0 ? int.MaxValue : idx;
                })
                .ThenByDescending(t => t.LastWriteTimeUtc)
                .ToArray(),
            _ => filtered.ToArray()
        };
    }

    public static LocalLibraryCard[] GroupAlbums(IReadOnlyList<LocalFolderTrack> rows, LocalLibrarySort sort = LocalLibrarySort.Recent)
    {
        var cards = rows.GroupBy(AlbumKeyOf, StringComparer.Ordinal).Select(group =>
        {
            var list = group.ToArray();
            var first = list[0];
            string title = string.IsNullOrWhiteSpace(first.Album) ? "Chưa có thông tin album" : first.Album;
            string? artist = first.AlbumArtist ?? first.Artist;
            string subtitle = !string.IsNullOrWhiteSpace(artist) ? $"{artist} · {list.Length} bài" : $"{list.Length} bài";
            return new LocalLibraryCard(title, subtitle, list, AlbumKey: group.Key);
        });

        return SortCards(cards, sort);
    }

    public static LocalLibraryCard[] GroupArtists(IReadOnlyList<LocalFolderTrack> rows, LocalLibrarySort sort = LocalLibrarySort.Recent)
    {
        var cards = rows.GroupBy(ArtistKeyOf, StringComparer.Ordinal).Select(group =>
        {
            var list = group.ToArray();
            var first = list[0];
            string title = first.Artist ?? first.AlbumArtist ?? "Chưa có thông tin nghệ sĩ";
            return new LocalLibraryCard(title, $"{list.Length} bài", list, ArtistKey: group.Key);
        });

        return SortCards(cards, sort);
    }

    private static LocalLibraryCard[] SortCards(IEnumerable<LocalLibraryCard> cards, LocalLibrarySort sort) => sort switch
    {
        LocalLibrarySort.NameAsc => cards.OrderBy(c => c.Title, StringComparer.CurrentCultureIgnoreCase).ToArray(),
        LocalLibrarySort.ModifiedNewest => cards.OrderByDescending(c => c.Rows.Max(r => r.LastWriteTimeUtc)).ToArray(),
        LocalLibrarySort.ModifiedOldest => cards.OrderBy(c => c.Rows.Min(r => r.LastWriteTimeUtc)).ToArray(),
        LocalLibrarySort.QualityDesc => cards
            .OrderByDescending(c => c.Rows.Max(r => r.BitsPerSample))
            .ThenByDescending(c => c.Rows.Max(r => r.SampleRate))
            .ThenBy(c => c.Title, StringComparer.CurrentCultureIgnoreCase).ToArray(),
        _ => cards.ToArray()
    };

    private static int IndexOfPath(IReadOnlyList<string> paths, string target)
    {
        for (int i = 0; i < paths.Count; i++)
        {
            if (string.Equals(paths[i], target, StringComparison.OrdinalIgnoreCase)) return i;
        }
        return -1;
    }
}
