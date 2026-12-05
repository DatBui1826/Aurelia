using Aurelia.Audio;

namespace Aurelia.App.Drive;

internal sealed class DrivePlaybackQueue(IEnumerable<DriveTrack> library, DriveTrack selected)
{
    public string AccountId { get; } = selected.AccountId;

    private readonly Queue<DriveTrack> _remaining = new(library
        .Where(track => track.AccountId == selected.AccountId)
        .SkipWhile(track => track.FileId != selected.FileId)
        .Skip(1));

    public int RemainingCount => _remaining.Count;

    public DriveTrack[] GetUpcoming() => _remaining.ToArray();

    public DriveTrack? TakeNext(PlaybackSnapshot snapshot) =>
        snapshot.ReachedEnd && _remaining.TryDequeue(out var next) ? next : null;
}
