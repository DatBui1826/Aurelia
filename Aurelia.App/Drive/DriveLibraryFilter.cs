using System.Globalization;
using System.Text;

namespace Aurelia.App.Drive;

internal readonly record struct DriveAlbumId(string AccountId, string Title, string Artist);

internal sealed record DriveAlbum(DriveAlbumId? Id, string Label, IReadOnlyList<DriveTrack> Tracks, int? AccountNumber = null);
internal sealed record DriveLibraryCard(string Title, string Subtitle, IReadOnlyList<DriveLibraryEntry> Rows,
    DriveAlbumId? Album = null, string? Artist = null)
{
    public string Label => $"{Title} · {Subtitle}";
}
internal sealed record DriveFolderOption(DriveFolderId? Id, string Label, IReadOnlyList<DriveTrack> Tracks, bool HasAccessWarning = false)
{
    public string DisplayLabel => HasAccessWarning ? $"{Label} · Không đọc được" : Label;

    public IEnumerable<DriveTrack> GetPinnedTracks(IReadOnlySet<DriveTrackId> pins) =>
        Tracks.Where(track => pins.Contains(track.Id));
}

internal sealed class DriveLibraryFilter
{
    private readonly IReadOnlyList<DriveLibraryEntry> _tracks;
    private readonly (DriveLibraryEntry Row, string SearchText, DriveAlbumId? Album)[] _entries;
    private readonly Dictionary<DriveFolderId, IReadOnlySet<DriveTrackId>> _folderTracks;
    private readonly Dictionary<DriveAlbumId, int> _duplicateAlbumAccounts;

    public DriveLibraryFilter(IReadOnlyList<DriveLibraryEntry> tracks, IReadOnlyList<DriveFolderMembership>? folders = null)
    {
        _tracks = tracks;
        _entries = tracks.Select(row => (row, SearchKey(row.Tags is null ? row.FileName :
            $"{row.FileName} {row.Label} {row.Tags.AlbumArtist}"), AlbumId(row))).ToArray();
        Albums = _entries.Where(entry => entry.Album.HasValue).GroupBy(entry => entry.Album!.Value)
            .GroupBy(album => (album.Key.Title, album.Key.Artist))
            .SelectMany(group => group.OrderBy(album => album.Key.AccountId, StringComparer.Ordinal)
                .Select((album, index) => new DriveAlbum(album.Key,
                    AlbumLabel(album.First().Row.Tags!, group.Count() > 1 ? index + 1 : null),
                    OrderAlbum(album.Select(entry => entry.Row)).Select(row => row.Track).ToArray(),
                    group.Count() > 1 ? index + 1 : null)))
            .OrderBy(album => album.Label, StringComparer.CurrentCultureIgnoreCase).ToArray();
        _duplicateAlbumAccounts = Albums.Where(album => album.AccountNumber.HasValue)
            .ToDictionary(album => album.Id!.Value, album => album.AccountNumber!.Value);
        folders ??= [];
        _folderTracks = folders.ToDictionary(folder => folder.Id, folder => folder.Tracks);
        if (folders.Count == 0)
        {
            Folders = [];
            return;
        }

        var tracksById = tracks.Select((row, index) => (row.Track, Index: index)).ToDictionary(row => row.Track.Id);
        Folders = folders.GroupBy(folder => folder.Name, StringComparer.OrdinalIgnoreCase)
            .SelectMany(group => group.OrderBy(folder => folder.Id.AccountId, StringComparer.Ordinal)
                .ThenBy(folder => folder.Id.FolderId, StringComparer.Ordinal)
                .Select((folder, index) => new DriveFolderOption(folder.Id,
                    group.Count() == 1 ? folder.Name : $"{folder.Name} · {folder.Id.FolderId} ({index + 1})",
                    folder.Tracks.Where(tracksById.ContainsKey).Select(id => tracksById[id])
                        .OrderBy(row => row.Index).Select(row => row.Track).ToArray(),
                    folder.HasAccessWarning)))
            .OrderBy(folder => folder.Label, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    public int Count => _tracks.Count;
    public IReadOnlyList<DriveLibraryEntry> Tracks => _tracks;
    public IReadOnlyList<DriveAlbum> Albums { get; }
    public IReadOnlyList<DriveFolderOption> Folders { get; }

    public DriveLibraryEntry? Find(DriveTrackId id) => _tracks.FirstOrDefault(row => row.Track.Id == id);

    public IReadOnlyList<DriveLibraryCard> GroupAlbums(IEnumerable<DriveLibraryEntry> rows) =>
        rows.GroupBy(AlbumId).Select(group =>
        {
            var tags = group.First().Tags;
            string count = group.Key is { } id && _duplicateAlbumAccounts.TryGetValue(id, out int account)
                ? $"{group.Count()} bài · Tài khoản Drive {account}"
                : $"{group.Count()} bài";
            string? artist = tags?.AlbumArtist ?? tags?.Artist;
            return new DriveLibraryCard(tags?.Album ?? "Chưa có thông tin album",
                group.Key is not null && artist is not null ? $"{artist} · {count}" : count,
                group.ToArray(), Album: group.Key);
        }).ToArray();

    public static IReadOnlyList<DriveLibraryCard> GroupArtists(IEnumerable<DriveLibraryEntry> rows) =>
        rows.GroupBy(ArtistKey).Select(group =>
        {
            var first = group.First();
            return new DriveLibraryCard(first.Tags?.Artist ?? first.Tags?.AlbumArtist ?? "Chưa có thông tin nghệ sĩ",
                $"{group.Count()} bài", group.ToArray(), Artist: group.Key);
        }).ToArray();

    public static string ArtistKey(DriveLibraryEntry row) => AlbumKey(row.Tags?.Artist ?? row.Tags?.AlbumArtist ?? "");

    public static IReadOnlyList<DriveFolder> SearchFolders(IReadOnlyList<DriveFolder> folders, string query,
        bool onlyWarnings = false)
    {
        IEnumerable<DriveFolder> candidates = onlyWarnings
            ? folders.Where(folder => folder.LastUnavailableCheckUtc is not null)
            : folders;
        string[] terms = SearchTerms(query);
        if (terms.Length == 0)
        {
            return onlyWarnings ? candidates.ToArray() : folders;
        }

        return candidates.Where(folder =>
        {
            string key = SearchKey($"{folder.Name} {folder.FolderId}");
            return terms.All(term => key.Contains(term, StringComparison.Ordinal));
        }).ToArray();
    }

    public IReadOnlyList<DriveLibraryEntry> Apply(string query, IReadOnlySet<DriveTrackId>? pinned = null, DriveAlbumId? album = null,
        DriveFolderId? folder = null, bool hiResOnly = false)
    {
        IReadOnlySet<DriveTrackId>? members = null;
        if (folder is { } id && !_folderTracks.TryGetValue(id, out members))
        {
            return [];
        }
        string[] terms = SearchTerms(query);
        if (terms.Length == 0 && pinned is null && album is null && members is null && !hiResOnly)
        {
            return _tracks;
        }

        var rows = _entries.Where(entry => (album is null || album == entry.Album) &&
            (members is null || members.Contains(entry.Row.Track.Id)) &&
            (pinned is null || pinned.Contains(entry.Row.Track.Id)) &&
            (!hiResOnly || entry.Row.Format?.IsHiRes == true) &&
            terms.All(term => entry.SearchText.Contains(term, StringComparison.Ordinal))).Select(entry => entry.Row);
        return (album is null ? rows : OrderAlbum(rows)).ToArray();
    }

    // OrderBy is stable, so tracks without numbers and ties keep their filename order.
    private static IOrderedEnumerable<DriveLibraryEntry> OrderAlbum(IEnumerable<DriveLibraryEntry> rows) =>
        rows.OrderBy(row => row.Tags!.TrackNumber == 0)
            .ThenBy(row => row.Tags!.TrackNumber == 0 ? 1U : Math.Max(1U, row.Tags.DiscNumber))
            .ThenBy(row => row.Tags!.TrackNumber);

    public static DriveAlbumId? AlbumId(DriveLibraryEntry row) => row.Tags is { Album: { } album } tags
        ? new DriveAlbumId(row.Track.AccountId, AlbumKey(album), AlbumKey(tags.AlbumArtist ?? tags.Artist ?? "")) : null;

    private static string AlbumKey(string value) => Normalize(value, NormalizationForm.FormC).ToUpperInvariant();

    private static string[] SearchTerms(string query) =>
        SearchKey(query).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    private static string AlbumLabel(AudioFileTags tags, int? accountNumber)
    {
        string? artist = tags.AlbumArtist ?? tags.Artist;
        string label = artist is null ? tags.Album! : $"{tags.Album} · {artist}";
        return accountNumber is null ? label : $"{label} · Tài khoản Drive {accountNumber}";
    }

    internal static string SearchKey(string text)
    {
        string decomposed = Normalize(text, NormalizationForm.FormD);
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

    private static string Normalize(string text, NormalizationForm form)
    {
        try
        {
            return text.Normalize(form);
        }
        catch (ArgumentException)
        {
            // File tags or incomplete search input can contain code points that cannot be normalized.
            return text;
        }
    }
}
