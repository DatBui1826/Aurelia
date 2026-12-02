using NAudio.Wave;

namespace Aurelia.Audio;

public sealed record TrackDetails(string FileName, TimeSpan Duration, TrackFormat Source,
    TrackFormat Decoded, TrackFormat Output, TrackFormat Mix);

public sealed record PlaybackSnapshot(TimeSpan Position, bool IsPlaying, Exception? Error);

// The application serializes commands and only reads the clock between commands.
public sealed class LocalPlayer : IDisposable
{
    // NAudio's shared-mode pause lets queued samples finish playing.
    private const int SharedBufferMilliseconds = 50;

    private WaveStream? _reader;
    private PlaybackSession? _session;
    private TimeSpan _startPosition;

    public TrackDetails? Track { get; private set; }

    public void Open(string path)
    {
        bool isFlac = Path.GetExtension(path).Equals(".flac", StringComparison.OrdinalIgnoreCase);
        TrackFormat? source = null;
        if (isFlac)
        {
            using var file = File.OpenRead(path);
            source = TrackFormat.ReadFlac(file);
        }
        else if (!Path.GetExtension(path).Equals(".wav", StringComparison.OrdinalIgnoreCase))
        {
            throw new NotSupportedException("Select a FLAC or WAV file.");
        }

        WaveStream reader = isFlac ? new MediaFoundationReader(path) : new WaveFileReader(path);
        PlaybackSession? session = null;
        try
        {
            session = new PlaybackSession(reader);
            var decoded = TrackFormat.FromWaveFormat(reader.WaveFormat);
            var track = new TrackDetails(Path.GetFileName(path), reader.TotalTime,
                source ?? TrackFormat.FromWaveFormat(reader.WaveFormat, "WAV"), decoded,
                TrackFormat.FromWaveFormat(session.Player.OutputWaveFormat),
                TrackFormat.FromWaveFormat(session.Player.DeviceMixFormat));
            Dispose();
            _reader = reader;
            _session = session;
            _startPosition = TimeSpan.Zero;
            Track = track;
        }
        catch
        {
            session?.Dispose();
            reader.Dispose();
            throw;
        }
    }

    public void TogglePlayback()
    {
        if (Track is null)
        {
            return;
        }

        if (_session is null)
        {
            Seek(_startPosition >= Track.Duration ? TimeSpan.Zero : _startPosition);
        }

        if (_session is null)
        {
            return;
        }

        if (_session.Player.PlaybackState == PlaybackState.Playing)
        {
            _session.Player.Pause();
            return;
        }

        PlaybackSnapshot snapshot = GetSnapshot();
        if (_session.Ended || snapshot.Position >= Track.Duration)
        {
            Seek(_session.Error is null ? TimeSpan.Zero : snapshot.Position);
        }

        _session?.Player.Play();
    }

    public void Seek(TimeSpan position)
    {
        if (Track is null || _reader is null)
        {
            return;
        }

        bool wasPlaying = _session?.Player.PlaybackState == PlaybackState.Playing;
        _session?.Dispose();
        _session = null;
        position = ClampPosition(position, Track.Duration);
        _reader.CurrentTime = position;
        _startPosition = position == Track.Duration ? position : _reader.CurrentTime;
        _session = new PlaybackSession(_reader) { LastPosition = _startPosition };
        Track = Track with
        {
            Output = TrackFormat.FromWaveFormat(_session.Player.OutputWaveFormat),
            Mix = TrackFormat.FromWaveFormat(_session.Player.DeviceMixFormat)
        };
        if (wasPlaying && position < Track.Duration)
        {
            _session.Player.Play();
        }
    }

    public PlaybackSnapshot GetSnapshot()
    {
        if (Track is null || _session is null)
        {
            return new PlaybackSnapshot(_startPosition, false, null);
        }

        var player = _session.Player;
        PlaybackState state = player.PlaybackState;
        if (_session.Ended)
        {
            var error = _session.Error;
            return new PlaybackSnapshot(error is null ? Track.Duration : _session.LastPosition,
                false, error);
        }

        if (state == PlaybackState.Stopped)
        {
            return new PlaybackSnapshot(_session.LastPosition, false, null);
        }

        long bytes = player.GetPosition();
        double seconds = (double)bytes / player.OutputWaveFormat.AverageBytesPerSecond;
        _session.LastPosition = ClampPosition(_startPosition + TimeSpan.FromSeconds(seconds), Track.Duration);
        return new PlaybackSnapshot(_session.LastPosition, state == PlaybackState.Playing, null);
    }

    private static TimeSpan ClampPosition(TimeSpan position, TimeSpan duration)
        => TimeSpan.FromTicks(Math.Clamp(position.Ticks, 0, duration.Ticks));

    public void Dispose()
    {
        try
        {
            _session?.Dispose();
        }
        finally
        {
            _session = null;
            _reader?.Dispose();
            _reader = null;
            Track = null;
            _startPosition = TimeSpan.Zero;
        }
    }

    private sealed class PlaybackSession : IDisposable
    {
        public WasapiPlayer Player { get; }
        public volatile bool Ended;
        public Exception? Error { get; private set; }
        public TimeSpan LastPosition { get; set; }

        public PlaybackSession(WaveStream reader)
        {
            Player = new WasapiPlayerBuilder().WithSharedMode().WithLatency(SharedBufferMilliseconds).Build();
            try
            {
                Player.Init(reader);
                Player.PlaybackStopped += OnStopped;
            }
            catch
            {
                Player.Dispose();
                throw;
            }
        }

        private void OnStopped(object? sender, StoppedEventArgs args)
        {
            Error = args.Exception;
            Ended = true;
        }

        public void Dispose()
        {
            Player.PlaybackStopped -= OnStopped;
            Player.Dispose();
        }
    }
}
