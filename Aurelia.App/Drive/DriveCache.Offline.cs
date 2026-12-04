using System.Text.Json;

namespace Aurelia.App.Drive;

internal sealed partial class DriveCache
{
    private const int MaxPinBytes = 64 * 1024;

    public DriveTrack? GetPinnedTrack(DriveTrack track) =>
        ReadPin(PinPath(track)) is { } saved && HasCachedCopy(saved, TrackPath(saved)) ? saved : null;

    public IReadOnlySet<DriveTrackId> ListPinnedTrackIds() => PinnedCopies().Select(track => track.Id).ToHashSet();

    public CachedTrack? TryPinExisting(DriveTrack track, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(directory))
        {
            return null;
        }

        using var cacheLock = LockCache();
        cancellationToken.ThrowIfCancellationRequested();
        return TryOpen(track) is { } file ? FinishOpen(track, file, keepOffline: true, cancellationToken) : null;
    }

    public void Unpin(DriveTrack track) => Unpin([track], CancellationToken.None);

    public void Unpin(IReadOnlyList<DriveTrack> tracks, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (tracks.Count == 0 || !Directory.Exists(directory))
        {
            return;
        }

        using var cacheLock = LockCache();
        using var pinLock = LockPins();
        foreach (var track in tracks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            File.Delete(PinPath(track));
        }
    }

    private string PinPath(DriveTrack track) => Path.Combine(directory, CacheKey(track.AccountId, track.FileId) + ".pin");

    private DriveTrack? ReadPin(string path)
    {
        if (!Directory.Exists(directory))
        {
            return null;
        }

        using var pinLock = LockPins();
        return ReadPinFile(path);
    }

    private DriveTrack? ReadPinFile(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length > MaxPinBytes)
            {
                return null;
            }

            var track = JsonSerializer.Deserialize<DriveTrack>(stream);
            return track is { Size: >= 42 } && !string.IsNullOrWhiteSpace(track.AccountId) &&
                !string.IsNullOrWhiteSpace(track.FileId) && !string.IsNullOrWhiteSpace(track.Revision) &&
                !string.IsNullOrWhiteSpace(track.Name) && PinPath(track).Equals(path, StringComparison.OrdinalIgnoreCase)
                ? track : null;
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException or JsonException)
        {
            return null;
        }
    }

    private HashSet<string> PinnedFiles() => PinnedCopies().Select(track => Path.GetFileName(TrackPath(track)))
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private IEnumerable<DriveTrack> PinnedCopies()
    {
        if (!Directory.Exists(directory))
        {
            yield break;
        }

        using var pinLock = LockPins();
        foreach (var path in Directory.EnumerateFiles(directory, "*.pin"))
        {
            if (ReadPinFile(path) is { } track && HasCachedCopy(track, TrackPath(track)))
            {
                yield return track;
            }
        }
    }

    private CachedTrack FinishOpen(DriveTrack track, CachedTrack file, bool keepOffline, CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (keepOffline)
            {
                string path = PinPath(track);
                using var pinLock = LockPins();
                if (ReadPinFile(path) != track)
                {
                    // Commit the pin only after the complete cache file is available.
                    string temp = path + ".tmp";
                    try
                    {
                        File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(track));
                        cancellationToken.ThrowIfCancellationRequested();
                        File.Move(temp, path, overwrite: true);
                    }
                    finally
                    {
                        File.Delete(temp);
                    }
                }
            }
            return file;
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    // A marker reader in another window can block Windows' atomic replacement. The cache
    // lock comes first for writers, and this lock is held only for short metadata operations.
    private FileStream LockPins()
    {
        string path = Path.Combine(directory, ".pins.lock");
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException exception) when (IsInUse(exception) && attempt < 30)
            {
                Thread.Sleep(10);
            }
        }
    }
}
