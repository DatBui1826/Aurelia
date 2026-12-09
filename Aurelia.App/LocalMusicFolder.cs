namespace Aurelia.App;

internal sealed record LocalFolderTrack(string Path, string RelativePath,
    string? TagTitle = null, string? Artist = null, string? Album = null,
    string? Quality = null, string? DurationText = null,
    DateTime LastWriteTimeUtc = default, int BitsPerSample = 0, int SampleRate = 0,
    string? AlbumArtist = null, uint DiscNumber = 0, uint TrackNumber = 0,
    string? GenreTags = null)
{
    public string Name => System.IO.Path.GetFileName(Path);
    public string DisplayTitle => TagTitle ?? System.IO.Path.GetFileNameWithoutExtension(Path);
    public string Credits => string.Join(" · ", new[] { Artist, Album }.Where(v => !string.IsNullOrWhiteSpace(v)));
    public string DisplayCredits => Credits.Length > 0 ? Credits : RelativePath;
    public string DisplayQuality => Quality ?? System.IO.Path.GetExtension(Path).TrimStart('.').ToUpperInvariant();
    public string DisplayDuration => DurationText ?? "";
    public bool IsHiRes => Aurelia.Audio.TrackFormat.IsHighResolution(BitsPerSample, SampleRate);
    public string Label => $"{DisplayTitle} · {DisplayCredits}";
    public IEnumerable<string> Genres => GenreTags?.Split('\u001f', StringSplitOptions.RemoveEmptyEntries) ?? [];
}

internal static class LocalMusicFolder
{
    public static string? LoadChoice(string settingFile) => LoadFolders(settingFile).FirstOrDefault();

    public static string[] LoadFolders(string settingFile)
    {
        try
        {
            return File.ReadAllLines(settingFile)
                .Select(line => line.Trim())
                .Where(line => line.Length > 0 && Path.IsPathFullyQualified(line))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return [];
        }
    }

    public static void RememberChoice(string settingFile, string folder) =>
        SaveFolders(settingFile, [Path.GetFullPath(folder)]);

    public static void SaveFolders(string settingFile, IEnumerable<string> folders)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(settingFile)!);
        var clean = folders.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        string partial = settingFile + $".{Guid.NewGuid():N}.part";
        try
        {
            File.WriteAllText(partial, string.Join(Environment.NewLine, clean));
            File.Move(partial, settingFile, overwrite: true);
        }
        finally
        {
            if (File.Exists(partial)) File.Delete(partial);
        }
    }

    public static LocalFolderTrack[] ReadMultiple(IEnumerable<string> folders, CancellationToken cancellationToken = default)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var all = new List<LocalFolderTrack>();
        foreach (string folder in folders)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Directory.Exists(folder)) continue;
            foreach (var track in Read(folder, cancellationToken))
            {
                if (seen.Add(track.Path)) all.Add(track);
            }
        }
        return Sort(all);
    }

    public static LocalFolderTrack[] Read(string path, CancellationToken cancellationToken = default)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System | FileAttributes.Hidden
        };
        var tracks = new List<LocalFolderTrack>();
        foreach (string file in Directory.EnumerateFiles(path, "*", options))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string extension = Path.GetExtension(file);
            if (Aurelia.Audio.LocalPlayer.IsSupportedExtension(extension))
            {
                DateTime modified = File.GetLastWriteTimeUtc(file);
                tracks.Add(new LocalFolderTrack(file, Path.GetRelativePath(path, file), LastWriteTimeUtc: modified));
            }
        }
        return Sort(tracks);
    }

    public static LocalFolderTrack[] Sort(IEnumerable<LocalFolderTrack> tracks) =>
        tracks.OrderBy(track => track.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(track => track.RelativePath, StringComparer.Ordinal).ToArray();
}
