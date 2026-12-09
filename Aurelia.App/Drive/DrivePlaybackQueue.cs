using Aurelia.Audio;

namespace Aurelia.App.Drive;

internal sealed class DrivePlaybackQueue : PlaybackQueue<DriveTrack>
{
    public DrivePlaybackQueue(IEnumerable<DriveTrack> library, DriveTrack selected, string? playlistName = null)
        : this(library.Where(track => playlistName is not null || track.AccountId == selected.AccountId).ToArray(), selected, playlistName)
    {
    }

    private DrivePlaybackQueue(DriveTrack[] tracks, DriveTrack selected, string? playlistName)
        : base(tracks, Array.FindIndex(tracks, track => track.Id == selected.Id))
    {
        AccountId = selected.AccountId;
        PlaylistName = playlistName;
    }

    public string AccountId { get; }
    public string? PlaylistName { get; }
    public bool AutoAdvance { get; set; } = true;

    public DriveTrack? TakeNext(PlaybackSnapshot snapshot)
    {
        if (!AutoAdvance || !snapshot.ReachedEnd || Peek(previous: false) is not { } next) return null;
        Move(previous: false);
        return next;
    }
}
