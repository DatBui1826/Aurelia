namespace Aurelia.Audio;

public sealed class EqFrequencyResponse
{
    private readonly double[] _gains;
    private readonly float _preampDb;

    internal EqFrequencyResponse(int sampleRate, double[] gains, float preampDb)
    {
        NyquistHz = sampleRate / 2d;
        _gains = gains;
        _preampDb = preampDb;
        PeakDb = gains.Max() + preampDb;
    }

    public double NyquistHz { get; }
    public double PeakDb { get; }

    public double GainAt(double frequencyHz)
    {
        double bin = Math.Clamp(frequencyHz, 0, NyquistHz) / NyquistHz * (_gains.Length - 1);
        int lower = (int)bin;
        int upper = Math.Min(lower + 1, _gains.Length - 1);
        return _gains[lower] + (_gains[upper] - _gains[lower]) * (bin - lower) + _preampDb;
    }

    public float RecommendedPreampDb => Math.Clamp((float)(-Math.Ceiling((PeakDb - _preampDb) * 10 - 0.0001) / 10),
        ParametricEqualizer.MinPreampDb, ParametricEqualizer.MaxPreampDb);
}
