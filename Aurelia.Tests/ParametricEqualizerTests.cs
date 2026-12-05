using Aurelia.Audio;
using NAudio.Wave;
using Xunit;
using Xunit.Abstractions;

namespace Aurelia.Tests;

public sealed class ParametricEqualizerTests(ITestOutputHelper log)
{
    private const int SampleRate = 48000;

    [Fact]
    public void FlatProfileLeavesTheOriginalProviderInPlace()
    {
        IWaveProvider source = Tone(1000).ToWaveProvider();
        var equalizer = new ParametricEqualizer(0, [new EqBand(1000, 0, 1)]);

        Assert.Same(source, equalizer.CreateOutput(source));
    }

    [Theory]
    [InlineData(EqFilterType.Peaking, 1000)]
    [InlineData(EqFilterType.LowShelf, 200)]
    [InlineData(EqFilterType.HighShelf, 5000)]
    public void ResponseMatchesRenderedGain(EqFilterType type, int frequency)
    {
        var equalizer = new ParametricEqualizer(-3, [new EqBand(1000, 6, 1, type), new EqBand(1000, -2, 1)]);
        float[] output = Render(equalizer, Tone(frequency), SampleRate);
        double gain = Math.Sqrt(output.Skip(SampleRate / 2).Average(value => value * value)) / (0.2 / Math.Sqrt(2));

        double measured = 20 * Math.Log10(gain);
        Assert.InRange(equalizer.MeasureResponse(SampleRate).GainAt(frequency), measured - 0.02, measured + 0.02);
    }

    [Fact]
    public void ResponsePreampUsesTheCombinedPeakAndRealFilterLimits()
    {
        var equalizer = new ParametricEqualizer(-3, [new EqBand(1000, 6.05f, 1), new EqBand(1000, 5, 1), new EqBand(9000, 20, 1)]);
        var response = equalizer.MeasureResponse(16000);
        Assert.Equal(8000, response.NyquistHz);
        Assert.InRange(response.PeakDb, 8.04, 8.06);
        Assert.Equal(-11.1f, response.RecommendedPreampDb);

        var excess = new ParametricEqualizer(0, [new EqBand(1000, 20, 1), new EqBand(1000, 20, 1)]);
        Assert.Equal(ParametricEqualizer.MinPreampDb, excess.MeasureResponse(SampleRate).RecommendedPreampDb);
        var flat = new ParametricEqualizer(-6, [new EqBand(8000, 15, 1)]).MeasureResponse(16000);
        Assert.Equal(-6, flat.GainAt(1000));
        Assert.Equal(0, flat.RecommendedPreampDb);
    }

    [Theory]
    [InlineData(1000, 1.98, 2.01)]
    [InlineData(70, 0.99, 1.02)]
    public void PeakBoostAffectsTheCenterMoreThanDistantFrequencies(int frequency, double minimum, double maximum)
    {
        var equalizer = new ParametricEqualizer(0, [new EqBand(1000, 6, 1.4f)]);
        float[] output = Render(equalizer, Tone(frequency), SampleRate);
        double gain = Math.Sqrt(output.Skip(SampleRate / 2).Average(value => value * value)) / (0.2 / Math.Sqrt(2));

        Assert.InRange(gain, minimum, maximum);
        log.WriteLine($"{frequency} Hz | {20 * Math.Log10(gain):F4} dB relative to input RMS");
    }

    [Theory]
    [InlineData(EqFilterType.LowShelf, 100, 10000)]
    [InlineData(EqFilterType.HighShelf, 10000, 100)]
    public void ShelfBoostsItsOwnEndOfTheSpectrum(EqFilterType type, int boosted, int unchanged)
    {
        var equalizer = new ParametricEqualizer(0, [new EqBand(1000, 6, 0.707f, type)]);
        Assert.InRange(MeasureGain(boosted), 1.97, 2.02);
        Assert.InRange(MeasureGain(1000), 1.40, 1.43);
        Assert.InRange(MeasureGain(unchanged), 0.99, 1.01);

        double MeasureGain(int frequency)
        {
            float[] output = Render(equalizer, Tone(frequency), SampleRate);
            return Math.Sqrt(output.Skip(SampleRate / 2).Average(value => value * value)) / (0.2 / Math.Sqrt(2));
        }
    }

    [Fact]
    public void StereoFilterHistoryDoesNotLeakIntoTheOtherChannel()
    {
        var equalizer = new ParametricEqualizer(0, [new EqBand(1000, 6, 1)]);
        var input = new Samples([0.5f, 0f, .. new float[1022]], SampleRate, 2);

        float[] output = Render(equalizer, input, 1024);

        Assert.NotEqual(0.5f, output[0]);
        Assert.All(output.Where((_, index) => index % 2 != 0), sample => Assert.Equal(0f, sample));
    }

    [Fact]
    public void PreampAndOutputLimitApplyToFloatSamples()
    {
        var equalizer = new ParametricEqualizer(-6, []);
        var input = new Samples([1f, 3f, -3f, float.NaN], SampleRate, 1);

        float[] output = Render(equalizer, input, 4);

        Assert.InRange(output[0], 0.500f, 0.502f);
        Assert.Equal([1f, -1f, 0f], output[1..]);
    }

    [Fact]
    public void BandsAboveNyquistAreSkippedForLowRateSources()
    {
        IWaveProvider source = new Samples([0.1f], 16000, 1).ToWaveProvider();
        var equalizer = new ParametricEqualizer(0, [new EqBand(8000, 6, 1), new EqBand(9000, -6, 1)]);

        Assert.Same(source, equalizer.CreateOutput(source));
    }

    [Theory]
    [InlineData(float.NaN, 1, 1)]
    [InlineData(1000, float.PositiveInfinity, 1)]
    [InlineData(1000, 1, 0)]
    public void InvalidFilterParametersAreRejected(float frequency, float gain, float q)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new ParametricEqualizer(0, [new EqBand(frequency, gain, q)]));
    }

    private static Samples Tone(int frequency) => new(Enumerable.Range(0, SampleRate)
        .Select(frame => (float)(0.2 * Math.Sin(2 * Math.PI * frequency * frame / SampleRate))).ToArray(), SampleRate, 1);

    private static float[] Render(ParametricEqualizer equalizer, Samples input, int length)
    {
        var output = equalizer.CreateOutput(input.ToWaveProvider()).ToSampleProvider();
        var result = new float[length];
        Assert.Equal(length, output.Read(result.AsSpan()));
        return result;
    }

    private sealed class Samples(float[] samples, int sampleRate, int channels) : ISampleProvider
    {
        private int _position;
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, channels);

        public int Read(Span<float> buffer)
        {
            int count = Math.Min(buffer.Length, samples.Length - _position);
            samples.AsSpan(_position, count).CopyTo(buffer);
            _position += count;
            return count;
        }
    }
}
