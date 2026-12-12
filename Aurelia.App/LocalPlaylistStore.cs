using System.Text;
using System.Text.Json;

namespace Aurelia.App;

internal sealed record LocalPlaylist(string Id, string Name, IReadOnlyList<string> TrackPaths);
internal sealed record LocalGenrePlaylist(string Key, string Name, IReadOnlyList<LocalFolderTrack> Tracks);

internal sealed class LocalPlaylistStore(string filePath)
{
    public const int NameLimit = 60;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public IReadOnlyList<LocalPlaylist> ReadAll()
    {
        if (!File.Exists(filePath)) return [];
        try
        {
            string json = File.ReadAllText(filePath);
            var lists = JsonSerializer.Deserialize<LocalPlaylist[]>(json, JsonOptions) ?? [];
            return lists.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    public static string FormatM3u8(string name, IReadOnlyList<string> trackPaths, Func<string, string?>? displayTitle = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine("#EXTM3U");
        if (!string.IsNullOrWhiteSpace(name))
        {
            sb.Append("#PLAYLIST:").AppendLine(name.Replace('\r', ' ').Replace('\n', ' ').Trim());
        }
        foreach (string path in DistinctPaths(trackPaths))
        {
            string title = displayTitle?.Invoke(path) ?? Path.GetFileNameWithoutExtension(path);
            sb.Append("#EXTINF:-1,").AppendLine(title.Replace('\r', ' ').Replace('\n', ' ').Trim());
            sb.AppendLine(path);
        }
        return sb.ToString();
    }

    public static string[] ParseM3u8(string content, string? baseDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(content)) return [];
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (string raw in content.Split(["\r\n", "\n", "\r"], StringSplitOptions.None))
        {
            string line = raw.Trim().TrimStart('\uFEFF');
            if (line.Length == 0 || line.StartsWith('#')) continue;
            string resolved = line;
            if (!Path.IsPathFullyQualified(resolved) && !string.IsNullOrWhiteSpace(baseDirectory))
            {
                try
                {
                    resolved = Path.GetFullPath(Path.Combine(baseDirectory, resolved));
                }
                catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    continue;
                }
            }
            if (seen.Add(resolved))
            {
                result.Add(resolved);
            }
        }
        return result.ToArray();
    }

    public LocalPlaylist? Create(string name, IEnumerable<string> trackPaths, bool copy = false)
    {
        string normalized = NormalizeName(name);
        var lists = ReadAll().ToList();
        string candidate = normalized;
        int suffixNum = 2;
        while (lists.Any(p => NameEquals(p.Name, candidate)))
        {
            if (!copy) return null;
            string suffix = $" ({suffixNum++})";
            candidate = FitName(normalized, NameLimit - suffix.Length) + suffix;
        }

        var distinctTracks = DistinctPaths(trackPaths);
        var created = new LocalPlaylist(Guid.NewGuid().ToString("N"), candidate, distinctTracks);
        lists.Add(created);
        SaveAll(lists);
        return created;
    }

    public LocalPlaylist? Update(string id, string name, IEnumerable<string> trackPaths)
    {
        string normalized = NormalizeName(name);
        var lists = ReadAll().ToList();
        int idx = lists.FindIndex(p => p.Id == id);
        if (idx < 0) return null;
        if (lists.Any(p => p.Id != id && NameEquals(p.Name, normalized))) return null;

        var updated = new LocalPlaylist(id, normalized, DistinctPaths(trackPaths));
        lists[idx] = updated;
        SaveAll(lists);
        return updated;
    }

    public bool Delete(string id)
    {
        var lists = ReadAll().ToList();
        int removed = lists.RemoveAll(p => p.Id == id);
        if (removed == 0) return false;
        SaveAll(lists);
        return true;
    }

    public LocalPlaylist? AddTrack(string id, string trackPath)
    {
        var lists = ReadAll().ToList();
        int idx = lists.FindIndex(p => p.Id == id);
        if (idx < 0) return null;
        var existing = lists[idx];
        var updatedTracks = DistinctPaths(existing.TrackPaths.Append(trackPath));
        var updated = existing with { TrackPaths = updatedTracks };
        lists[idx] = updated;
        SaveAll(lists);
        return updated;
    }

    public static IReadOnlyList<LocalGenrePlaylist> GroupByGenre(IReadOnlyList<LocalFolderTrack> tracks)
    {
        var buckets = new Dictionary<string, (string Label, List<LocalFolderTrack> Tracks)>(StringComparer.OrdinalIgnoreCase);
        foreach (var track in tracks)
        {
            foreach (string rawGenre in track.Genres)
            {
                string genre = rawGenre.Trim();
                if (genre.Length == 0) continue;
                string key = genre.ToUpperInvariant();
                if (!buckets.TryGetValue(key, out var bucket))
                {
                    bucket = (genre, []);
                    buckets[key] = bucket;
                }
                if (!bucket.Tracks.Contains(track))
                {
                    bucket.Tracks.Add(track);
                }
            }
        }
        return buckets
            .Select(kv => new LocalGenrePlaylist(kv.Key, kv.Value.Label, kv.Value.Tracks.ToArray()))
            .OrderByDescending(g => g.Tracks.Count)
            .ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
    }

    public static string NormalizeName(string value)
    {
        string name = value.Trim().Normalize(NormalizationForm.FormC);
        if (name.Length is < 1 or > NameLimit || name.Any(char.IsControl))
        {
            throw new ArgumentException($"Tên playlist cần từ 1 đến {NameLimit} ký tự trên một dòng.");
        }
        return name;
    }

    public static string FitName(string name, int limit = NameLimit)
    {
        if (name.Length <= limit) return name;
        int length = char.IsHighSurrogate(name[limit - 1]) ? limit - 1 : limit;
        return name[..length].TrimEnd();
    }

    private static bool NameEquals(string a, string b) =>
        string.Equals(a.Trim().Normalize(NormalizationForm.FormC), b.Trim().Normalize(NormalizationForm.FormC), StringComparison.OrdinalIgnoreCase);

    private static string[] DistinctPaths(IEnumerable<string> paths)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (string p in paths)
        {
            if (!string.IsNullOrWhiteSpace(p) && seen.Add(p))
            {
                result.Add(p);
            }
        }
        return result.ToArray();
    }

    private void SaveAll(IReadOnlyList<LocalPlaylist> lists)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        string temp = filePath + $".{Guid.NewGuid():N}.part";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(lists, JsonOptions));
            File.Move(temp, filePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}
