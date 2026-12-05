using NAudio.Dsp;
using NAudio.Wave;
using System.Numerics;
using Complex = NAudio.Dsp.Complex;

namespace Aurelia.Audio;

public enum EqFilterType { Peaking, LowShelf, HighShelf }

public sealed record EqBand(float FrequencyHz, float GainDb, float Q, EqFilterType Type = EqFilterType.Peaking);

public sealed class ParametricEqualizer
{
    public const int MaxBands = 20;
    public const float MinFrequencyHz = 20;
    public const float MaxFrequencyHz = 20000;
    public const float MinGainDb = -20;
    public const float MaxGainDb = 20;
    public const float MinQ = 0.1f;
    public const float MaxQ = 10;
    public const float MinPreampDb = -24;
    public const float MaxPreampDb = 0;

    public float PreampDb { get; }
    public IReadOnlyList<EqBand> Bands { get; }

    public ParametricEqualizer(float preampDb, IEnumerable<EqBand> bands)
    {
        Validate(preampDb, MinPreampDb, MaxPreampDb, nameof(preampDb));
        var copy = bands.Take(MaxBands + 1).ToArray();
        if (copy.Length > MaxBands)
        {
            throw new ArgumentOutOfRangeException(nameof(bands), $"At most {MaxBands} bands are supported.");
        }

        foreach (EqBand band in copy)
        {
            ValidateBand(band);
        }

        PreampDb = preampDb;
        Bands = Array.AsReadOnly(copy);
    }

    public IWaveProvider CreateOutput(IWaveProvider source)
    {
        // Keep the original speaker mapping for multichannel sources.
        if (source.WaveFormat.Channels is < 1 or > 2)
        {
            return source;
        }

        var activeBands = ActiveBands(source.WaveFormat.SampleRate).ToArray();
        if (PreampDb == 0 && activeBands.Length == 0)
        {
            return source;
        }

        ISampleProvider samples;
        try
        {
            samples = source.ToSampleProvider();
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            return source;
        }

        return new FilteredSamples(samples, PreampDb, activeBands).ToWaveProvider();
    }

    public EqFrequencyResponse MeasureResponse(int sampleRate)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        var filters = ActiveBands(sampleRate).Select(band => CreateFilter(sampleRate, band)).ToArray();
        if (filters.Length == 0)
        {
            return new EqFrequencyResponse(sampleRate, [0, 0], PreampDb);
        }

        // About one second of impulse response resolves narrow filters at the low end.
        int order = BitOperations.Log2((uint)Math.Clamp(sampleRate - 1, 4095, 524287)) + 1;
        var impulse = new float[1 << order];
        impulse[0] = 1;
        foreach (BiQuadFilter filter in filters)
        {
            filter.Transform(impulse, impulse);
        }

        var spectrum = new Complex[impulse.Length];
        for (int index = 0; index < impulse.Length; index++)
        {
            spectrum[index].X = impulse[index];
        }

        FastFourierTransform.FFT(true, order, spectrum);
        var gains = new double[spectrum.Length / 2 + 1];
        for (int index = 0; index < gains.Length; index++)
        {
            double real = spectrum[index].X * (double)spectrum.Length;
            double imaginary = spectrum[index].Y * (double)spectrum.Length;
            gains[index] = 10 * Math.Log10(Math.Max(1e-16, real * real + imaginary * imaginary));
        }

        return new EqFrequencyResponse(sampleRate, gains, PreampDb);
    }

    private IEnumerable<EqBand> ActiveBands(int sampleRate) =>
        Bands.Where(band => band.GainDb != 0 && band.FrequencyHz < sampleRate / 2);

    internal static void ValidateBand(EqBand band)
    {
        Validate(band.FrequencyHz, MinFrequencyHz, MaxFrequencyHz, nameof(band.FrequencyHz));
        Validate(band.GainDb, MinGainDb, MaxGainDb, nameof(band.GainDb));
        Validate(band.Q, MinQ, MaxQ, nameof(band.Q));
        if (!Enum.IsDefined(band.Type))
        {
            throw new ArgumentOutOfRangeException(nameof(band.Type));
        }
    }

    private static BiQuadFilter CreateFilter(int sampleRate, EqBand band)
    {
        if (band.Type == EqFilterType.Peaking)
        {
            return BiQuadFilter.PeakingEQ(sampleRate, band.FrequencyHz, band.Q, band.GainDb);
        }

        // Equalizer APO specifies Q. NAudio's shelf constructors take the equivalent RBJ slope S.
        double a = Math.Pow(10, band.GainDb / 40d);
        double q = band.Q;
        float slope = (float)(1 / (1 + (1 / (q * q) - 2) / (a + 1 / a)));
        return band.Type == EqFilterType.LowShelf
            ? BiQuadFilter.LowShelf(sampleRate, band.FrequencyHz, slope, band.GainDb)
            : BiQuadFilter.HighShelf(sampleRate, band.FrequencyHz, slope, band.GainDb);
    }

    private static void Validate(float value, float minimum, float maximum, string name)
    {
        if (!float.IsFinite(value) || value < minimum || value > maximum)
        {
            throw new ArgumentOutOfRangeException(name, value, $"Expected a value between {minimum} and {maximum}.");
        }
    }

    private sealed class FilteredSamples : ISampleProvider
    {
        private readonly ISampleProvider _source;
        private readonly float _preamp;
        private readonly BiQuadFilter[][] _filters;
        private int _nextChannel;

        public FilteredSamples(ISampleProvider source, float preampDb, EqBand[] bands)
        {
            _source = source;
            _preamp = MathF.Pow(10, preampDb / 20);
            _filters = new BiQuadFilter[source.WaveFormat.Channels][];
            for (int channel = 0; channel < _filters.Length; channel++)
            {
                _filters[channel] = bands.Select(band => CreateFilter(source.WaveFormat.SampleRate, band)).ToArray();
            }
        }

        public WaveFormat WaveFormat => _source.WaveFormat;

        public int Read(Span<float> buffer)
        {
            int read = _source.Read(buffer);
            for (int index = 0; index < read; index++)
            {
                float sample = float.IsFinite(buffer[index]) ? buffer[index] * _preamp : 0;
                foreach (BiQuadFilter filter in _filters[_nextChannel])
                {
                    sample = filter.Transform(sample);
                }

                buffer[index] = Math.Clamp(sample, -1f, 1f);
                _nextChannel = (_nextChannel + 1) % _filters.Length;
            }

            return read;
        }
    }
}
