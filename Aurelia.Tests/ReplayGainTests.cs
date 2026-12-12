using Aurelia.Audio;
using NAudio.Wave;
using Xunit;

namespace Aurelia.Tests;

public sealed class ReplayGainTests
{
    [Fact]
    public void ComputesLinearGainWithPeakProtectionAndBounds()
    {
        Assert.Equal(1.0f, ReplayGain.ComputeLinearGain(null, null));
        Assert.Equal(1.0f, ReplayGain.ComputeLinearGain(double.NaN, 0.9));

        float negative = ReplayGain.ComputeLinearGain(-6.0, 0.9);
        Assert.InRange(negative, 0.495f, 0.505f);

        // +6 dB (~2x) would clip peak 0.8 -> clamped to 1/0.8 = 1.25
        float clipped = ReplayGain.ComputeLinearGain(6.0, 0.8, preventClipping: true);
        Assert.Equal(1.25f, clipped, precision: 3);

        // Extreme values clamp to [-18 dB, +12 dB]
        Assert.Equal(MathF.Pow(10f, -18f / 20f), ReplayGain.ComputeLinearGain(-40.0, null), precision: 3);
    }

    [Fact]
    public void WrapBypassesUnityGainAndScalesAudioSamples()
    {
        var format = WaveFormat.CreateIeeeFloatWaveFormat(44100, 2);
        var source = new ConstantFloatProvider(format, [0.5f, -0.5f, 0.8f, -0.8f]);

        Assert.Same(source, ReplayGain.Wrap(source, 1.0f));

        var scaled = ReplayGain.Wrap(source, 0.5f);
        Assert.NotSame(source, scaled);

        var bytes = new byte[16];
        int read = scaled.Read(bytes);
        Assert.Equal(16, read);
        Assert.Equal(0.25f, BitConverter.ToSingle(bytes, 0), precision: 3);
        Assert.Equal(-0.25f, BitConverter.ToSingle(bytes, 4), precision: 3);
        Assert.Equal(0.40f, BitConverter.ToSingle(bytes, 8), precision: 3);
        Assert.Equal(-0.40f, BitConverter.ToSingle(bytes, 12), precision: 3);
    }

    private sealed class ConstantFloatProvider(WaveFormat format, float[] samples) : IWaveProvider
    {
        private int _pos;
        public WaveFormat WaveFormat => format;

        public int Read(Span<byte> buffer)
        {
            int samplesWanted = Math.Min(buffer.Length / 4, samples.Length - _pos);
            for (int i = 0; i < samplesWanted; i++)
            {
                BitConverter.TryWriteBytes(buffer.Slice(i * 4, 4), samples[_pos++]);
            }
            return samplesWanted * 4;
        }
    }
}
