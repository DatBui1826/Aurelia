using NAudio.Wave;

namespace Aurelia.Audio;

public enum ReplayGainMode
{
    Off = 0,
    Track = 1,
    Album = 2
}

public static class ReplayGain
{
    public const double MinGainDb = -18.0;
    public const double MaxGainDb = 12.0;

    public static float ComputeLinearGain(double? gainDb, double? peak, float preampDb = 0f, bool preventClipping = true)
    {
        if (gainDb is not { } db || !double.IsFinite(db))
        {
            return 1.0f;
        }

        double effectiveDb = Math.Clamp(db + preampDb, MinGainDb, MaxGainDb);
        double linear = Math.Pow(10.0, effectiveDb / 20.0);
        if (preventClipping && peak is { } pk && double.IsFinite(pk) && pk > 0 && linear * pk > 1.0)
        {
            linear = 1.0 / pk;
        }
        return (float)Math.Clamp(linear, 0.05, 4.0);
    }

    public static IWaveProvider Wrap(IWaveProvider source, float linearGain)
    {
        if (!float.IsFinite(linearGain) || MathF.Abs(linearGain - 1.0f) < 0.0005f)
        {
            return source;
        }

        if (source.WaveFormat.Channels is < 1 or > 2)
        {
            return source;
        }

        try
        {
            return new GainSampleProvider(source.ToSampleProvider(), linearGain).ToWaveProvider();
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException)
        {
            return source;
        }
    }

    private sealed class GainSampleProvider(ISampleProvider source, float gain) : ISampleProvider
    {
        public WaveFormat WaveFormat => source.WaveFormat;

        public int Read(Span<float> buffer)
        {
            int read = source.Read(buffer);
            for (int i = 0; i < read; i++)
            {
                float scaled = float.IsFinite(buffer[i]) ? buffer[i] * gain : 0f;
                buffer[i] = Math.Clamp(scaled, -1.0f, 1.0f);
            }
            return read;
        }
    }
}
