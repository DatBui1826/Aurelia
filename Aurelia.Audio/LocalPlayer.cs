using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wave;

namespace Aurelia.Audio;

public enum PlaybackMode { Shared, Exclusive }
public enum ExclusiveFallbackReason { UnsupportedFormat, EndpointUnavailable }
public sealed record ExclusiveFallback(ExclusiveFallbackReason Reason, int? ErrorCode = null);

public sealed record TrackDetails(string FileName, TimeSpan Duration, TrackFormat Source,
    TrackFormat Decoded, TrackFormat Output, TrackFormat Mix)
{
    public TrackFormat WasapiInput { get; init; } = Decoded;
    public bool IsEqualized { get; init; }
    public float? EqualizerPreampDb { get; init; }
    public string? OutputDeviceName { get; init; }
    public PlaybackMode OutputMode { get; init; }
    public ExclusiveFallback? Fallback { get; init; }
}

public sealed record PlaybackSnapshot(TimeSpan Position, bool IsPlaying, Exception? Error)
{
    public bool ReachedEnd { get; init; }
}

// The application serializes commands and only reads the clock between commands.
public sealed class LocalPlayer : IDisposable
{
    // NAudio lets queued samples finish playing on pause.
    private const int BufferMilliseconds = 50;
    private const int EndpointNotFound = unchecked((int)0x80070490);
    private const int DeviceInUse = unchecked((int)0x8889000A);

    private WaveStream? _reader;
    private string? _trackPath;
    private PlaybackSession? _session;
    private TimeSpan _startPosition;
    private ParametricEqualizer? _equalizer;
    private readonly object _preloadLock = new();
    private PreloadedTrack? _preloaded;

    public static readonly string[] SupportedExtensions = [".flac", ".wav", ".m4a", ".aiff", ".aif", ".mp3"];
    public static bool IsSupportedExtension(string extension) =>
        SupportedExtensions.Any(ext => extension.Equals(ext, StringComparison.OrdinalIgnoreCase));

    public TrackDetails? Track { get; private set; }
    public bool EqualizerEnabled => _equalizer is not null;
    public float ReplayGainLinear { get; private set; } = 1.0f;
    public bool HasPlaybackSession => _session is not null;
    public string? OutputDeviceId => _session?.Player.DeviceId;
    public string? PreferredDeviceId { get; private set; }
    public bool IsOutputSuspended { get; private set; }
    public bool PreferExclusive { get; private set; }
    public float? SharedVolume => _session is { Mode: PlaybackMode.Shared } session ? session.Player.Volume : null;
    public float AudioLevel => _session is { Player.PlaybackState: PlaybackState.Playing } session ? session.AudioLevel : 0f;

    public static IReadOnlyList<(string? Id, string Name)> ListOutputDevices()
    {
        var list = new List<(string? Id, string Name)> { (null, "Mặc định của Windows") };
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                using (device)
                {
                    list.Add((device.ID, device.FriendlyName));
                }
            }
        }
        catch (Exception error) when (error is COMException or InvalidOperationException)
        {
            Debug.WriteLine(error);
        }
        return list;
    }

    public void SetPreferredDevice(string? deviceId)
    {
        if (string.Equals(PreferredDeviceId, deviceId, StringComparison.Ordinal)) return;
        PreferredDeviceId = deviceId;
        if (Track is { } track && _reader is { } reader && !IsOutputSuspended)
        {
            RestartSession(reader, track, _equalizer, PreferExclusive, position: null, allowOutputChange: true);
        }
    }

    public bool ClearDeadPreferredDevice()
    {
        if (string.IsNullOrWhiteSpace(PreferredDeviceId))
        {
            return false;
        }
        using var device = PlaybackSession.TryResolveDevice(PreferredDeviceId);
        if (device is not null)
        {
            return false;
        }
        PreferredDeviceId = null;
        return true;
    }

    public void ApplyOutputMode()
    {
        if (Track is { } track && _reader is { } reader && !IsOutputSuspended && IsOutputModeChangePending)
        {
            RestartSession(reader, track, _equalizer, PreferExclusive, position: null, allowOutputChange: true);
        }
    }

    public void FallbackToSharedFromExclusiveError(int? errorCode = null)
    {
        if (Track is not { } track || _reader is not { } reader || IsOutputSuspended)
        {
            return;
        }
        var fallback = new ExclusiveFallback(ExclusiveFallbackReason.EndpointUnavailable, errorCode);
        RestartSession(reader, track, _equalizer, preferExclusive: false, position: null,
            allowOutputChange: true, overrideFallback: fallback);
        _session?.Player.Play();
    }

    public void SetSharedVolume(float volume)
    {
        if (_session is { Mode: PlaybackMode.Shared } session) session.Player.Volume = Math.Clamp(volume, 0, 1);
    }

    public bool IsOutputModeChangePending => Track is not null && PreferExclusive != CurrentOutputPreference;

    private bool CurrentOutputPreference => _session?.PreferExclusive ?? PreferExclusive;

    public bool IsOutputDifferentFrom(string? deviceId) => _session is { } session &&
        !string.Equals(session.Player.DeviceId, deviceId, StringComparison.Ordinal);

    public static bool IsOutputLost(Exception? error) => error is COMException
    {
        HResult: AudioClientErrorCode.DeviceInvalidated or AudioClientErrorCode.ResourcesInvalidated or
            AudioClientErrorCode.ServiceNotRunning
    };

    public void SuspendOutput(TimeSpan? position = null)
    {
        if (Track is { } track && _session is not null)
        {
            SuspendOutputAt(ClampPosition(position ?? ReadPositionForRestart(), track.Duration));
        }
    }

    private sealed record PreloadedTrack(string Path, WaveStream Reader, TrackFormat Source, TrackFormat Decoded, TimeSpan Duration);

    private static (WaveStream Reader, TrackFormat Source) OpenWaveStream(string path)
    {
        string ext = Path.GetExtension(path);
        bool isFlac = ext.Equals(".flac", StringComparison.OrdinalIgnoreCase);
        bool isWav = ext.Equals(".wav", StringComparison.OrdinalIgnoreCase);
        bool isAiff = ext.Equals(".aiff", StringComparison.OrdinalIgnoreCase) || ext.Equals(".aif", StringComparison.OrdinalIgnoreCase);
        bool isMf = ext.Equals(".m4a", StringComparison.OrdinalIgnoreCase) || ext.Equals(".mp3", StringComparison.OrdinalIgnoreCase);

        TrackFormat? source = null;
        if (isFlac)
        {
            using var file = File.OpenRead(path);
            source = TrackFormat.ReadFlac(file);
        }
        else if (!isWav && !isAiff && !isMf)
        {
            throw new NotSupportedException("Select a FLAC, WAV, ALAC (M4A), AIFF, or MP3 file.");
        }

        WaveStream reader = isWav ? new WaveFileReader(path)
            : isAiff ? new AiffFileReader(path)
            : new MediaFoundationReader(path);
        string sourceLabel = isWav ? "WAV" : isAiff ? "AIFF" : ext.TrimStart('.').ToUpperInvariant();
        return (reader, source ?? TrackFormat.FromWaveFormat(reader.WaveFormat, sourceLabel));
    }

    private void ClearPreloaded()
    {
        PreloadedTrack? stale;
        lock (_preloadLock)
        {
            stale = _preloaded;
            _preloaded = null;
        }
        stale?.Reader.Dispose();
        _session?.ClearStagedGapless();
    }

    public void PreloadNext(string? nextPath)
    {
        if (string.IsNullOrWhiteSpace(nextPath) || !File.Exists(nextPath))
        {
            ClearPreloaded();
            return;
        }

        string ext = Path.GetExtension(nextPath);
        if (!IsSupportedExtension(ext))
        {
            ClearPreloaded();
            return;
        }

        lock (_preloadLock)
        {
            if (_preloaded is { } existing && string.Equals(existing.Path, nextPath, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            if (_session?.StagedNextPath is { } stagedPath && string.Equals(stagedPath, nextPath, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }

        ClearPreloaded();

        try
        {
            var (reader, source) = OpenWaveStream(nextPath);
            var preloaded = new PreloadedTrack(nextPath, reader, source,
                TrackFormat.FromWaveFormat(reader.WaveFormat), reader.TotalTime);

            bool staged = _session is { } session && ReplayGainLinear == 1.0f && session.TryStageGapless(preloaded);
            if (!staged)
            {
                lock (_preloadLock)
                {
                    if (_preloaded is null)
                    {
                        _preloaded = preloaded;
                        preloaded = null;
                    }
                }
                preloaded?.Reader.Dispose();
            }
        }
        catch (Exception error)
        {
            Debug.WriteLine($"PreloadNext skipped: {error.Message}");
        }
    }

    public string? ConsumeGaplessTransition()
    {
        if (_session is not { } session || !session.IsGaplessTransitionReady())
        {
            return null;
        }

        if (session.ConsumeTransitioned(out double transitionSeconds, out var oldReader) is not { } next)
        {
            return null;
        }

        oldReader?.Dispose();
        _reader = next.Reader;
        _trackPath = next.Path;
        _startPosition = -TimeSpan.FromSeconds(transitionSeconds);
        session.LastPosition = TimeSpan.Zero;
        Track = new TrackDetails(Path.GetFileName(next.Path), next.Duration,
            next.Source, next.Decoded,
            TrackFormat.FromWaveFormat(session.Player.OutputWaveFormat),
            TrackFormat.FromWaveFormat(session.Player.DeviceMixFormat))
        {
            WasapiInput = next.Source,
            IsEqualized = session.IsEqualized,
            EqualizerPreampDb = session.EqualizerPreampDb,
            OutputDeviceName = session.Player.DeviceFriendlyName,
            OutputMode = session.Mode,
            Fallback = session.Fallback
        };
        return next.Path;
    }

    public void Open(string path)
    {
        WaveStream? reader = null;
        TrackFormat source;
        PreloadedTrack? consumed = null;
        lock (_preloadLock)
        {
            if (_preloaded is { } pre && string.Equals(pre.Path, path, StringComparison.OrdinalIgnoreCase))
            {
                consumed = pre;
                _preloaded = null;
            }
        }

        if (consumed is not null)
        {
            reader = consumed.Reader;
            source = consumed.Source;
        }
        else
        {
            (reader, source) = OpenWaveStream(path);
        }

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

            session = new PlaybackSession(reader, _equalizer, ReplayGainLinear, PreferExclusive, PreferredDeviceId);
            var track = new TrackDetails(Path.GetFileName(path), duration,
                source, decoded,
                TrackFormat.FromWaveFormat(session.Player.OutputWaveFormat),
                TrackFormat.FromWaveFormat(session.Player.DeviceMixFormat))
            {
                WasapiInput = session.Input,
                IsEqualized = session.IsEqualized,
                EqualizerPreampDb = session.EqualizerPreampDb,
                OutputDeviceName = session.Player.DeviceFriendlyName,
                OutputMode = session.Mode,
                Fallback = session.Fallback
            };
            Dispose();
            _reader = reader;
            _trackPath = path;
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

    public void TogglePlayback() => SetPlaying(_session?.Player.PlaybackState != PlaybackState.Playing);

    public void SetPlaying(bool playing)
    {
        if (Track is not { } track || _reader is not { } reader)
        {
            return;
        }

        if (!playing)
        {
            if (_session is { Mode: PlaybackMode.Exclusive })
            {
                // Many Windows WASAPI Exclusive drivers loop the last DMA ring-buffer frames
                // on IAudioClient::Stop() (Pause), causing continuous buzzing. Release the
                // exclusive session at the exact pause position and reopen seamlessly on Play.
                TimeSpan pausePosition = ClampPosition(ReadPositionForRestart(), track.Duration);
                ReleaseOutputAt(pausePosition);
            }
            else
            {
                _session?.Player.Pause();
            }
            return;
        }

        PlaybackSnapshot snapshot = GetSnapshot();
        bool atEnd = _session?.Ended == true || snapshot.Position >= track.Duration;
        if (_session is null || atEnd || IsOutputLost(snapshot.Error) ||
            (IsOutputModeChangePending && !snapshot.IsPlaying))
        {
            TimeSpan target = atEnd && snapshot.Error is null ? TimeSpan.Zero : snapshot.Position;
            RestartSession(reader, track, _equalizer, PreferExclusive, target, allowOutputChange: true);
        }

        PlayCurrentSessionOrFallback(reader, track);
    }

    private void PlayCurrentSessionOrFallback(WaveStream reader, TrackDetails track)
    {
        if (_session is not { } session)
        {
            return;
        }

        try
        {
            session.Player.Play();
        }
        catch (Exception ex) when (session.Mode == PlaybackMode.Exclusive && ex is COMException or InvalidOperationException)
        {
            var fallback = new ExclusiveFallback(ExclusiveFallbackReason.EndpointUnavailable, (ex as COMException)?.HResult);
            RestartSession(reader, track, _equalizer, preferExclusive: false, position: null,
                allowOutputChange: true, overrideFallback: fallback);
            _session?.Player.Play();
        }
    }

    public void Seek(TimeSpan position)
    {
        ClearPreloaded();
        UpdateOutput(_equalizer, position);
    }

    public void SetReplayGainLinear(float linearGain)
    {
        float clamped = float.IsFinite(linearGain) ? Math.Clamp(linearGain, 0.05f, 4.0f) : 1.0f;
        if (MathF.Abs(ReplayGainLinear - clamped) < 0.0005f)
        {
            return;
        }

        ReplayGainLinear = clamped;
        ClearPreloaded();
        if (Track is not null && _reader is not null && !IsOutputSuspended)
        {
            UpdateOutput(_equalizer, null);
        }
    }

    public void SetEqualizer(ParametricEqualizer? equalizer, TimeSpan? position = null)
    {
        if (ReferenceEquals(_equalizer, equalizer) && position is null)
        {
            return;
        }

        UpdateOutput(equalizer, position);
        _equalizer = equalizer;
    }

    public void SetPreferExclusive(bool enabled) => PreferExclusive = enabled;

    public void ResetEqualizerOutput(ParametricEqualizer? equalizer, TimeSpan? position = null)
    {
        _equalizer = equalizer;
        TimeSpan target = ClampPosition(position ?? _session?.LastPosition ?? _startPosition, Track?.Duration ?? TimeSpan.Zero);
        ReleaseOutputAt(target);
    }

    private void UpdateOutput(ParametricEqualizer? equalizer, TimeSpan? position)
    {
        if (Track is not { } track || _reader is not { } reader)
        {
            return;
        }

        if (IsOutputSuspended || (_session is null && PreferExclusive && ReferenceEquals(_equalizer, equalizer)))
        {
            _startPosition = ClampPosition(position ?? _startPosition, track.Duration);
            return;
        }

        RestartSession(reader, track, equalizer, CurrentOutputPreference, position);
    }

    private void RestartSession(WaveStream reader, TrackDetails track, ParametricEqualizer? equalizer,
        bool preferExclusive, TimeSpan? position, bool allowOutputChange = false, ExclusiveFallback? overrideFallback = null)
    {
        OutputCheckpoint? previous = null;
        PlaybackSession? replacement = null;
        try
        {
            // Always release the active WASAPI session before seeking MediaFoundationReader
            // to prevent concurrent reader access and COM deadlocks during rapid seeks.
            if (_session is not null)
            {
                previous = ReadOutputCheckpoint();
                ReleaseOutputAt(previous.Value.Position);
            }

            OutputCheckpoint current = previous ?? ReadOutputCheckpoint();
            TimeSpan target = ClampPosition(position ?? current.Position, track.Duration);
            // Windows Media Foundation's FLAC IMFSourceReader deadlocks inside ReadSample after
            // repeated SetCurrentPosition seeks on the same instance. Reopening a fresh reader
            // (~17ms) guarantees every seek starts from a clean demuxer state.
            if (reader is MediaFoundationReader && !string.IsNullOrWhiteSpace(_trackPath) && File.Exists(_trackPath))
            {
                var fresh = new MediaFoundationReader(_trackPath);
                reader.Dispose();
                reader = fresh;
                _reader = fresh;
            }
            reader.CurrentTime = target;
            _startPosition = target == track.Duration ? target : reader.CurrentTime;
            replacement = new PlaybackSession(reader, equalizer, ReplayGainLinear, preferExclusive, PreferredDeviceId);

            // Windows can change the default while a seek or EQ command is already in progress.
            bool changed = current.DeviceId is not null &&
                !string.Equals(current.DeviceId, replacement.Player.DeviceId, StringComparison.Ordinal);
            if (!allowOutputChange && (changed || current.OutputLost))
            {
                SuspendOutputAt(target);
                replacement.Dispose();
                return;
            }

            replacement.LastPosition = _startPosition;
            var updatedTrack = track with
            {
                Output = TrackFormat.FromWaveFormat(replacement.Player.OutputWaveFormat),
                Mix = TrackFormat.FromWaveFormat(replacement.Player.DeviceMixFormat),
                WasapiInput = replacement.Input,
                IsEqualized = replacement.IsEqualized,
                EqualizerPreampDb = replacement.EqualizerPreampDb,
                OutputDeviceName = replacement.Player.DeviceFriendlyName,
                OutputMode = replacement.Mode,
                Fallback = overrideFallback ?? replacement.Fallback
            };
            if (current.WasPlaying && target < track.Duration)
            {
                try
                {
                    replacement.Player.Play();
                }
                catch (Exception ex) when (replacement.Mode == PlaybackMode.Exclusive && ex is COMException or InvalidOperationException)
                {
                    replacement.Dispose();
                    replacement = null;
                    reader.CurrentTime = target;
                    _startPosition = target == track.Duration ? target : reader.CurrentTime;
                    var sharedFallback = new ExclusiveFallback(ExclusiveFallbackReason.EndpointUnavailable, (ex as COMException)?.HResult);
                    replacement = new PlaybackSession(reader, equalizer, ReplayGainLinear, preferExclusive: false, PreferredDeviceId);
                    replacement.LastPosition = _startPosition;
                    updatedTrack = track with
                    {
                        Output = TrackFormat.FromWaveFormat(replacement.Player.OutputWaveFormat),
                        Mix = TrackFormat.FromWaveFormat(replacement.Player.DeviceMixFormat),
                        WasapiInput = replacement.Input,
                        IsEqualized = replacement.IsEqualized,
                        EqualizerPreampDb = replacement.EqualizerPreampDb,
                        OutputDeviceName = replacement.Player.DeviceFriendlyName,
                        OutputMode = replacement.Mode,
                        Fallback = sharedFallback
                    };
                    replacement.Player.Play();
                }
            }

            _session = replacement;
            Track = updatedTrack;
            IsOutputSuspended = false;
        }
        catch (Exception exception)
        {
            bool outputUnavailable = IsOutputLost(exception) ||
                (replacement is null && exception is COMException { HResult: EndpointNotFound });
            try
            {
                replacement?.Dispose();
            }
            finally
            {
                if (outputUnavailable)
                {
                    TimeSpan target = position ?? previous?.Position ?? ReadPositionForRestart();
                    SuspendOutputAt(ClampPosition(target, track.Duration));
                }
                else
                {
                    TryRestoreOutput(previous);
                }
            }

            if (allowOutputChange || !outputUnavailable)
            {
                throw;
            }
        }
    }

    // Two clients on the same endpoint may coexist only when both are shared.
    private bool MustReleaseOutputFirst(bool preferExclusive) => _session is not null &&
        (preferExclusive || _session.Mode == PlaybackMode.Exclusive);

    private OutputCheckpoint ReadOutputCheckpoint()
    {
        var player = _session?.Player;
        try
        {
            PlaybackSnapshot snapshot = GetSnapshot();
            return new OutputCheckpoint(snapshot.Position, snapshot.IsPlaying, player?.DeviceId,
                IsOutputLost(snapshot.Error), CurrentOutputPreference);
        }
        catch (COMException)
        {
            return new OutputCheckpoint(_session?.LastPosition ?? _startPosition,
                player?.PlaybackState == PlaybackState.Playing, player?.DeviceId, false, CurrentOutputPreference);
        }
    }

    private void TryRestoreOutput(OutputCheckpoint? previous)
    {
        if (IsOutputSuspended || previous is not { } checkpoint || _session is not null ||
            _reader is not { } reader || Track is not { } track)
        {
            return;
        }

        _startPosition = checkpoint.Position;
        try
        {
            RestartSession(reader, track, _equalizer, checkpoint.PreferExclusive, checkpoint.Position);
            if (checkpoint.OutputLost || IsOutputDifferentFrom(checkpoint.DeviceId))
            {
                SuspendOutputAt(checkpoint.Position);
            }
            else if (checkpoint.WasPlaying && checkpoint.Position < track.Duration)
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

    private readonly record struct OutputCheckpoint(
        TimeSpan Position, bool WasPlaying, string? DeviceId, bool OutputLost, bool PreferExclusive);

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
        ClearPreloaded();
        var previous = _session;
        _session = null;
        _startPosition = position;
        previous?.Dispose();
    }

    private void SuspendOutputAt(TimeSpan position)
    {
        IsOutputSuspended = true;
        ReleaseOutputAt(position);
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
                false, error) { ReachedEnd = error is null };
        }

        if (state == PlaybackState.Stopped)
        {
            return new PlaybackSnapshot(_session.LastPosition, false, null);
        }

        long bytes;
        try
        {
            bytes = player.GetPosition();
        }
        catch (COMException exception) when (IsOutputLost(exception))
        {
            return new PlaybackSnapshot(_session.LastPosition, false, exception);
        }
        double seconds = (double)bytes / player.OutputWaveFormat.AverageBytesPerSecond;
        TimeSpan measured = ClampPosition(_startPosition + TimeSpan.FromSeconds(seconds), Track.Duration);
        if (measured > _session.LastPosition)
        {
            _session.LastPosition = measured;
        }
        return new PlaybackSnapshot(_session.LastPosition, state == PlaybackState.Playing, null);
    }

    private static TimeSpan ClampPosition(TimeSpan position, TimeSpan duration)
        => TimeSpan.FromTicks(Math.Clamp(position.Ticks, 0, duration.Ticks));

    public void Dispose()
    {
        ClearPreloaded();
        try
        {
            _session?.Dispose();
        }
        finally
        {
            _session = null;
            _reader?.Dispose();
            _reader = null;
            _trackPath = null;
            Track = null;
            _startPosition = TimeSpan.Zero;
            IsOutputSuspended = false;
        }
    }

    private sealed class PlaybackSession : IDisposable
    {
        public WasapiPlayer Player { get; }
        public volatile bool Ended;
        public Exception? Error { get; private set; }
        public TimeSpan LastPosition { get; set; }
        public TrackFormat Input { get; }
        public bool IsEqualized { get; }
        public float? EqualizerPreampDb { get; }
        public bool PreferExclusive { get; }
        public PlaybackMode Mode { get; }
        public ExclusiveFallback? Fallback { get; }
        private readonly LevelMeterProvider _meter;
        private readonly GaplessWaveProvider _gapless;
        private readonly WaveStream _initialReader;
        private PreloadedTrack? _stagedNext;
        private bool _consumedTransition;
        public float AudioLevel => _meter.Level;
        public string? StagedNextPath => _stagedNext?.Path;

        public PlaybackSession(WaveStream reader, ParametricEqualizer? equalizer, float replayGainLinear,
            bool preferExclusive, string? preferredDeviceId = null)
        {
            PreferExclusive = preferExclusive;
            _initialReader = reader;
            _gapless = new GaplessWaveProvider(reader);
            IWaveProvider gained = ReplayGain.Wrap(_gapless, replayGainLinear);
            IWaveProvider source = equalizer?.CreateOutput(gained) ?? gained;
            Input = TrackFormat.FromWaveFormat(source.WaveFormat);
            IsEqualized = !ReferenceEquals(source, _gapless);
            EqualizerPreampDb = IsEqualized ? equalizer?.PreampDb : null;
            _meter = new LevelMeterProvider(source);
            IWaveProvider input = _meter;
            WasapiPlayer? exclusive = null;
            if (preferExclusive)
            {
                exclusive = TryOpenExclusive(input, preferredDeviceId, out var fallback);
                Fallback = fallback;
            }

            Mode = exclusive is null ? PlaybackMode.Shared : PlaybackMode.Exclusive;
            Player = exclusive ?? OpenShared(input, preferredDeviceId);
            Player.PlaybackStopped += OnStopped;
        }

        public bool TryStageGapless(PreloadedTrack next)
        {
            if (_consumedTransition || _stagedNext is not null) return false;
            if (_gapless.TryStageNext(next.Reader))
            {
                _stagedNext = next;
                return true;
            }
            return false;
        }

        public void ClearStagedGapless()
        {
            _gapless.TakeUnusedNext();
            var unused = Interlocked.Exchange(ref _stagedNext, null);
            unused?.Reader.Dispose();
        }

        public bool IsGaplessTransitionReady()
        {
            if (_consumedTransition || !_gapless.Transitioned || _stagedNext is null)
            {
                return false;
            }
            if (Ended) return true;
            double transitionSeconds = (double)_gapless.TransitionByteOffset / _gapless.WaveFormat.AverageBytesPerSecond;
            try
            {
                double renderedSeconds = (double)Player.GetPosition() / Player.OutputWaveFormat.AverageBytesPerSecond;
                return renderedSeconds >= Math.Max(0, transitionSeconds - 0.05);
            }
            catch (COMException)
            {
                return false;
            }
        }

        public PreloadedTrack? ConsumeTransitioned(out double transitionSeconds, out WaveStream? oldReader)
        {
            transitionSeconds = 0;
            oldReader = null;
            if (_consumedTransition || !_gapless.Transitioned) return null;
            var next = Interlocked.Exchange(ref _stagedNext, null);
            if (next is null) return null;
            _consumedTransition = true;
            transitionSeconds = (double)_gapless.TransitionByteOffset / _gapless.WaveFormat.AverageBytesPerSecond;
            oldReader = _initialReader;
            return next;
        }

        internal static MMDevice? TryResolveDevice(string? deviceId)
        {
            if (string.IsNullOrWhiteSpace(deviceId)) return null;
            try
            {
                using var enumerator = new MMDeviceEnumerator();
                var device = enumerator.GetDevice(deviceId);
                if (device.State == DeviceState.Active) return device;
                device.Dispose();
            }
            catch (Exception error) when (error is COMException or InvalidOperationException)
            {
                Debug.WriteLine(error);
            }
            return null;
        }

        private static WasapiPlayer OpenShared(IWaveProvider input, string? preferredDeviceId)
        {
            var builder = new WasapiPlayerBuilder().WithSharedMode().WithLatency(BufferMilliseconds);
            var device = TryResolveDevice(preferredDeviceId);
            WasapiPlayer player;
            try
            {
                if (device is not null) builder = builder.WithDevice(device);
                player = builder.Build();
            }
            catch
            {
                device?.Dispose();
                throw;
            }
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

        private static WasapiPlayer? TryOpenExclusive(IWaveProvider input, string? preferredDeviceId, out ExclusiveFallback? fallback)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                WasapiPlayer? candidate = null;
                MMDevice? device = null;
                try
                {
                    // NAudio's event-driven Exclusive path releases zero frames at EOF, which WASAPI rejects.
                    var builder = new WasapiPlayerBuilder().WithExclusiveMode().WithPollingSync().WithLatency(BufferMilliseconds);
                    device = TryResolveDevice(preferredDeviceId);
                    if (device is not null) builder = builder.WithDevice(device);
                    candidate = builder.Build();
                    device = null;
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
                catch (COMException exception) when (attempt == 0 && exception.HResult == DeviceInUse)
                {
                    candidate?.Dispose();
                    candidate = null;
                    Thread.Sleep(120);
                    continue;
                }
                catch (COMException exception)
                {
                    fallback = new ExclusiveFallback(ExclusiveFallbackReason.EndpointUnavailable, exception.HResult);
                    return null;
                }
                catch (Exception exception) when (exception is InvalidOperationException or ArgumentException)
                {
                    fallback = new ExclusiveFallback(ExclusiveFallbackReason.EndpointUnavailable);
                    return null;
                }
                finally
                {
                    device?.Dispose();
                    candidate?.Dispose();
                }
            }

            fallback = new ExclusiveFallback(ExclusiveFallbackReason.EndpointUnavailable);
            return null;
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

        private sealed class LevelMeterProvider(IWaveProvider source) : IWaveProvider
        {
            private float _level;
            public WaveFormat WaveFormat => source.WaveFormat;
            public float Level => Volatile.Read(ref _level);

            public int Read(Span<byte> buffer)
            {
                int read = source.Read(buffer);
                if (read > 0)
                {
                    Volatile.Write(ref _level, MeasureRms(buffer[..read], WaveFormat));
                }
                else
                {
                    Volatile.Write(ref _level, 0f);
                }
                return read;
            }

            private static float MeasureRms(ReadOnlySpan<byte> data, WaveFormat format)
            {
                var standard = (format as WaveFormatExtensible)?.ToStandardWaveFormat() ?? format;
                int bits = standard.BitsPerSample;
                int bytesPerSample = bits / 8;
                if (bytesPerSample <= 0 || data.Length < bytesPerSample) return 0f;

                int totalSamples = data.Length / bytesPerSample;
                int step = Math.Max(1, totalSamples / 64);
                double sumSq = 0;
                int count = 0;

                if (standard.Encoding == WaveFormatEncoding.IeeeFloat && bits == 32)
                {
                    for (int i = 0; i < totalSamples; i += step)
                    {
                        float sample = BitConverter.ToSingle(data.Slice(i * 4, 4));
                        if (float.IsFinite(sample))
                        {
                            sumSq += sample * sample;
                            count++;
                        }
                    }
                }
                else if (standard.Encoding == WaveFormatEncoding.Pcm && bits == 16)
                {
                    for (int i = 0; i < totalSamples; i += step)
                    {
                        float sample = BitConverter.ToInt16(data.Slice(i * 2, 2)) / 32768f;
                        sumSq += sample * sample;
                        count++;
                    }
                }
                else if (standard.Encoding == WaveFormatEncoding.Pcm && bits == 24)
                {
                    for (int i = 0; i < totalSamples; i += step)
                    {
                        int o = i * 3;
                        int raw = data[o] | (data[o + 1] << 8) | ((sbyte)data[o + 2] << 16);
                        float sample = raw / 8388608f;
                        sumSq += sample * sample;
                        count++;
                    }
                }
                else if (standard.Encoding == WaveFormatEncoding.Pcm && bits == 32)
                {
                    for (int i = 0; i < totalSamples; i += step)
                    {
                        float sample = BitConverter.ToInt32(data.Slice(i * 4, 4)) / 2147483648f;
                        sumSq += sample * sample;
                        count++;
                    }
                }

                if (count == 0) return 0f;
                float rms = (float)Math.Sqrt(sumSq / count);
                return Math.Clamp(MathF.Pow(rms, 0.65f) * 1.35f, 0f, 1f);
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
