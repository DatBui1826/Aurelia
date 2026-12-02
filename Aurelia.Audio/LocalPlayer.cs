using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.Wave;

namespace Aurelia.Audio;

public enum PlaybackMode { Shared, Exclusive }
public enum ExclusiveFallbackReason { UnsupportedFormat, EndpointUnavailable }
public sealed record ExclusiveFallback(ExclusiveFallbackReason Reason, int? ErrorCode = null);

public sealed record TrackDetails(string FileName, TimeSpan Duration, TrackFormat Source,
    TrackFormat Decoded, TrackFormat Output, TrackFormat Mix)
{
    public bool IsEqualized { get; init; }
    public string? OutputDeviceName { get; init; }
    public PlaybackMode OutputMode { get; init; }
    public ExclusiveFallback? Fallback { get; init; }
}

public sealed record PlaybackSnapshot(TimeSpan Position, bool IsPlaying, Exception? Error);

// The application serializes commands and only reads the clock between commands.
public sealed class LocalPlayer : IDisposable
{
    // NAudio lets queued samples finish playing on pause.
    private const int BufferMilliseconds = 50;

    private WaveStream? _reader;
    private PlaybackSession? _session;
    private TimeSpan _startPosition;
    private ParametricEqualizer? _equalizer;

    public TrackDetails? Track { get; private set; }
    public bool EqualizerEnabled => _equalizer is not null;
    public bool HasPlaybackSession => _session is not null;
    public bool PreferExclusive { get; private set; }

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
        OutputCheckpoint? previous = null;
        try
        {
            var decoded = TrackFormat.FromWaveFormat(reader.WaveFormat);
            TimeSpan duration = reader.TotalTime;
            if (MustReleaseOutputFirst(PreferExclusive))
            {
                previous = ReadOutputCheckpoint();
                ReleaseOutputAt(previous.Value.Position);
            }

            session = new PlaybackSession(reader, _equalizer, PreferExclusive);
            var track = new TrackDetails(Path.GetFileName(path), duration,
                source ?? TrackFormat.FromWaveFormat(reader.WaveFormat, "WAV"), decoded,
                TrackFormat.FromWaveFormat(session.Player.OutputWaveFormat),
                TrackFormat.FromWaveFormat(session.Player.DeviceMixFormat))
            {
                IsEqualized = session.IsEqualized,
                OutputDeviceName = session.Player.DeviceFriendlyName,
                OutputMode = session.Mode,
                Fallback = session.Fallback
            };
            Dispose();
            _reader = reader;
            _session = session;
            _startPosition = TimeSpan.Zero;
            Track = track;
        }
        catch
        {
            try
            {
                session?.Dispose();
                reader.Dispose();
            }
            finally
            {
                TryRestoreOutput(previous);
            }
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
        if (Track is { } track && _reader is { } reader)
        {
            RestartSession(reader, track, _equalizer, PreferExclusive, position);
        }
    }

    public void SetEqualizer(ParametricEqualizer? equalizer, TimeSpan? position = null)
    {
        if (ReferenceEquals(_equalizer, equalizer) && position is null)
        {
            return;
        }

        if (Track is { } track && _reader is { } reader)
        {
            RestartSession(reader, track, equalizer, PreferExclusive, position);
        }

        _equalizer = equalizer;
    }

    public void SetPreferExclusive(bool enabled, TimeSpan? position = null)
    {
        if (PreferExclusive == enabled && position is null)
        {
            return;
        }

        if (Track is { } track && _reader is { } reader)
        {
            RestartSession(reader, track, _equalizer, enabled, position);
        }

        PreferExclusive = enabled;
    }

    public void ResetEqualizerOutput(ParametricEqualizer? equalizer, TimeSpan? position = null)
    {
        _equalizer = equalizer;
        TimeSpan target = ClampPosition(position ?? _session?.LastPosition ?? _startPosition, Track?.Duration ?? TimeSpan.Zero);
        ReleaseOutputAt(target);
    }

    private void RestartSession(WaveStream reader, TrackDetails track, ParametricEqualizer? equalizer,
        bool preferExclusive, TimeSpan? position)
    {
        OutputCheckpoint? previous = null;
        PlaybackSession? replacement = null;
        try
        {
            if (MustReleaseOutputFirst(preferExclusive))
            {
                previous = ReadOutputCheckpoint();
                ReleaseOutputAt(previous.Value.Position);
            }

            replacement = new PlaybackSession(reader, equalizer, preferExclusive);
            OutputCheckpoint current = previous ?? ReadOutputCheckpoint();
            TimeSpan target = ClampPosition(position ?? current.Position, track.Duration);
            if (_session is not null)
            {
                previous = current;
            }
            ReleaseOutputAt(target);
            reader.CurrentTime = target;
            _startPosition = target == track.Duration ? target : reader.CurrentTime;
            replacement.LastPosition = _startPosition;
            var updatedTrack = track with
            {
                Output = TrackFormat.FromWaveFormat(replacement.Player.OutputWaveFormat),
                Mix = TrackFormat.FromWaveFormat(replacement.Player.DeviceMixFormat),
                IsEqualized = replacement.IsEqualized,
                OutputDeviceName = replacement.Player.DeviceFriendlyName,
                OutputMode = replacement.Mode,
                Fallback = replacement.Fallback
            };
            if (current.WasPlaying && target < track.Duration)
            {
                replacement.Player.Play();
            }

            _session = replacement;
            Track = updatedTrack;
        }
        catch
        {
            try
            {
                replacement?.Dispose();
            }
            finally
            {
                TryRestoreOutput(previous);
            }
            throw;
        }
    }

    // Two clients on the same endpoint may coexist only when both are shared.
    private bool MustReleaseOutputFirst(bool preferExclusive) => _session is not null &&
        (preferExclusive || _session.Mode == PlaybackMode.Exclusive);

    private OutputCheckpoint ReadOutputCheckpoint()
    {
        bool wasPlaying = _session?.Player.PlaybackState == PlaybackState.Playing;
        return new OutputCheckpoint(ReadPositionForRestart(), wasPlaying);
    }

    private void TryRestoreOutput(OutputCheckpoint? previous)
    {
        if (previous is not { } checkpoint || _session is not null || _reader is not { } reader || Track is not { } track)
        {
            return;
        }

        _startPosition = checkpoint.Position;
        try
        {
            RestartSession(reader, track, _equalizer, PreferExclusive, checkpoint.Position);
            if (checkpoint.WasPlaying && checkpoint.Position < track.Duration)
            {
                _session?.Player.Play();
            }
        }
        catch (Exception restoreError)
        {
            // Preserve the original command error if the endpoint is still unavailable.
            Debug.WriteLine(restoreError);
        }
    }

    private readonly record struct OutputCheckpoint(TimeSpan Position, bool WasPlaying);

    private TimeSpan ReadPositionForRestart()
    {
        try
        {
            return GetSnapshot().Position;
        }
        catch (COMException)
        {
            return _session?.LastPosition ?? _startPosition;
        }
    }

    private void ReleaseOutputAt(TimeSpan position)
    {
        var previous = _session;
        _session = null;
        _startPosition = position;
        previous?.Dispose();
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
        public bool IsEqualized { get; }
        public PlaybackMode Mode { get; }
        public ExclusiveFallback? Fallback { get; }

        public PlaybackSession(WaveStream reader, ParametricEqualizer? equalizer, bool preferExclusive)
        {
            IWaveProvider input = equalizer?.CreateOutput(reader) ?? reader;
            IsEqualized = !ReferenceEquals(input, reader);
            WasapiPlayer? exclusive = null;
            if (preferExclusive)
            {
                exclusive = TryOpenExclusive(input, out var fallback);
                Fallback = fallback;
            }

            Mode = exclusive is null ? PlaybackMode.Shared : PlaybackMode.Exclusive;
            Player = exclusive ?? OpenShared(input);
            Player.PlaybackStopped += OnStopped;
        }

        private static WasapiPlayer OpenShared(IWaveProvider input)
        {
            var player = new WasapiPlayerBuilder().WithSharedMode().WithLatency(BufferMilliseconds).Build();
            try
            {
                player.Init(input);
                return player;
            }
            catch
            {
                player.Dispose();
                throw;
            }
        }

        private static WasapiPlayer? TryOpenExclusive(IWaveProvider input, out ExclusiveFallback? fallback)
        {
            WasapiPlayer? candidate = null;
            try
            {
                // NAudio's event-driven Exclusive path releases zero frames at EOF, which WASAPI rejects.
                candidate = new WasapiPlayerBuilder().WithExclusiveMode().WithPollingSync().WithLatency(BufferMilliseconds).Build();
                if (!candidate.GetPlaybackCapability(input.WaveFormat).Supported)
                {
                    fallback = new ExclusiveFallback(ExclusiveFallbackReason.UnsupportedFormat);
                    return null;
                }

                candidate.Init(new ExclusiveTailProvider(input, candidate));
                var opened = candidate;
                candidate = null;
                fallback = null;
                return opened;
            }
            catch (NotSupportedException)
            {
                fallback = new ExclusiveFallback(ExclusiveFallbackReason.UnsupportedFormat);
                return null;
            }
            catch (COMException exception)
            {
                fallback = new ExclusiveFallback(ExclusiveFallbackReason.EndpointUnavailable, exception.HResult);
                return null;
            }
            finally
            {
                candidate?.Dispose();
            }
        }

        private sealed class ExclusiveTailProvider(IWaveProvider input, WasapiPlayer player) : IWaveProvider
        {
            private readonly byte _silence = SilenceByte(input.WaveFormat);
            private long _sourceFrames;
            private int _silenceFrames;
            private bool _ended;

            public WaveFormat WaveFormat => input.WaveFormat;

            public int Read(Span<byte> buffer)
            {
                int frameSize = WaveFormat.BlockAlign;
                if (!_ended)
                {
                    int read = input.Read(buffer);
                    _sourceFrames += read / frameSize;
                    if (read != 0)
                    {
                        return read;
                    }
                    _ended = true;
                }

                // Wait for the last real frames to play, even when a driver allocates a larger buffer.
                if (_sourceFrames == 0 || _silenceFrames >= WaveFormat.SampleRate ||
                    player.GetPosition() / player.OutputWaveFormat.BlockAlign >= _sourceFrames)
                {
                    return 0;
                }

                int frames = Math.Min(buffer.Length / frameSize, WaveFormat.SampleRate - _silenceFrames);
                int bytes = frames * frameSize;
                buffer[..bytes].Fill(_silence);
                _silenceFrames += frames;
                return bytes;
            }

            private static byte SilenceByte(WaveFormat format)
            {
                var standard = (format as WaveFormatExtensible)?.ToStandardWaveFormat() ?? format;
                return standard.Encoding == WaveFormatEncoding.Pcm && standard.BitsPerSample == 8 ? (byte)128 : (byte)0;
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
