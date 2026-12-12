using NAudio.Wave;

namespace Aurelia.Audio;

public sealed class GaplessWaveProvider(IWaveProvider initial, Action? onTransition = null) : IWaveProvider
{
    private readonly IWaveProvider _initial = initial;
    private IWaveProvider _current = initial;
    private IWaveProvider? _next;
    private long _currentBytesRead;
    private long _transitionByteOffset;
    private int _transitioned;

    public WaveFormat WaveFormat => _initial.WaveFormat;
    public long TransitionByteOffset => Interlocked.Read(ref _transitionByteOffset);
    public bool Transitioned => Volatile.Read(ref _transitioned) != 0;
    public IWaveProvider? PreviousSource => Transitioned ? _initial : null;

    public bool TryStageNext(IWaveProvider next)
    {
        ArgumentNullException.ThrowIfNull(next);
        if (Transitioned || !WaveFormatMatches(_initial.WaveFormat, next.WaveFormat))
        {
            return false;
        }

        return Interlocked.CompareExchange(ref _next, next, null) is null;
    }

    public IWaveProvider? TakeUnusedNext() => Transitioned ? null : Interlocked.Exchange(ref _next, null);

    public int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public int Read(Span<byte> buffer)
    {
        int totalRead = 0;
        while (totalRead < buffer.Length)
        {
            int read = _current.Read(buffer[totalRead..]);
            if (read > 0)
            {
                totalRead += read;
                _currentBytesRead += read;
                continue;
            }

            if (Interlocked.Exchange(ref _next, null) is not { } next)
            {
                break;
            }

            Interlocked.Exchange(ref _transitionByteOffset, _currentBytesRead);
            _current = next;
            _currentBytesRead = 0;
            Volatile.Write(ref _transitioned, 1);
            onTransition?.Invoke();
        }
        return totalRead;
    }

    public static bool WaveFormatMatches(WaveFormat a, WaveFormat b)
    {
        var stdA = (a as WaveFormatExtensible)?.ToStandardWaveFormat() ?? a;
        var stdB = (b as WaveFormatExtensible)?.ToStandardWaveFormat() ?? b;
        return stdA.Encoding == stdB.Encoding &&
               stdA.SampleRate == stdB.SampleRate &&
               stdA.BitsPerSample == stdB.BitsPerSample &&
               stdA.Channels == stdB.Channels;
    }
}
