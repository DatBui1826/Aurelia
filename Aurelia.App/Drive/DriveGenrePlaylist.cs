namespace Aurelia.App.Drive;

internal sealed record DriveGenrePlaylist(string Key, string Name, IReadOnlyList<DriveTrackId> Tracks)
{
    public static IReadOnlyList<DriveGenrePlaylist> FromLibrary(IEnumerable<DriveLibraryEntry> library)
    {
        var groups = new Dictionary<string, List<DriveTrackId>>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in library.OrderBy(track => track.Title, StringComparer.CurrentCultureIgnoreCase))
        {
            foreach (string genre in (row.Tags?.Genres ?? []).DefaultIfEmpty(""))
            {
                if (!groups.TryGetValue(genre, out var tracks))
                {
                    groups.Add(genre, tracks = []);
                }
                tracks.Add(row.Track.Id);
            }
        }

        return groups.OrderBy(group => group.Key.Length == 0).ThenBy(group => group.Key, StringComparer.CurrentCultureIgnoreCase)
            .Select(group => new DriveGenrePlaylist(group.Key, group.Key.Length == 0 ? "Chưa rõ thể loại" : group.Key, group.Value.ToArray()))
            .ToArray();
    }
}
