using System.Numerics;
using NAudio.Wave;

namespace Aurelia.Audio;

public sealed record AudioSpectrumReport(
    int SampleRate,
    double PeakDb,
    double CutoffKhz,
    bool LikelyUpscaled,
    bool TrueHiRes,
    string Verdict,
    double[] NormalizedBands);

public static class AudioSpectrumInspector
{
    private const int FftSize = 4096;
    private const int BandCount = 12;

    public static AudioSpectrumReport Analyze(string filePath)
    {
        string ext = Path.GetExtension(filePath);
        static WaveStream OpenReader(string path, string extension) =>
            extension.Equals(".wav", StringComparison.OrdinalIgnoreCase)
                ? new WaveFileReader(path)
                : (extension.Equals(".aiff", StringComparison.OrdinalIgnoreCase) || extension.Equals(".aif", StringComparison.OrdinalIgnoreCase))
                    ? new AiffFileReader(path)
                    : new MediaFoundationReader(path);

        int sampleRate;
        int channels;
        double totalSeconds;
        using (WaveStream probe = OpenReader(filePath, ext))
        {
            sampleRate = probe.WaveFormat.SampleRate;
            channels = Math.Max(1, probe.WaveFormat.Channels);
            totalSeconds = probe.TotalTime.TotalSeconds;
        }

        var windows = new List<float[]>(6);
        float maxAbs = 0f;
        int readCount = FftSize * channels;
        var interleaved = new float[readCount];

        int segmentCount = totalSeconds >= 20 ? 5 : 3;
        for (int s = 0; s < segmentCount; s++)
        {
            // Open a fresh reader per segment so MediaFoundation FLAC never deadlocks on repeated seeks.
            using WaveStream reader = OpenReader(filePath, ext);
            if (totalSeconds > 4)
            {
                double frac = 0.18 + 0.64 * s / Math.Max(1, segmentCount - 1);
                try { reader.CurrentTime = TimeSpan.FromSeconds(totalSeconds * frac); }
                catch { break; }
            }

            ISampleProvider samples = reader.ToSampleProvider();
            int got = samples.Read(interleaved.AsSpan());
            int frames = got / channels;
            if (frames < FftSize) continue;

            var mono = new float[FftSize];
            for (int i = 0; i < FftSize; i++)
            {
                float sum = 0f;
                int baseIdx = i * channels;
                for (int c = 0; c < channels; c++)
                {
                    float v = interleaved[baseIdx + c];
                    float abs = MathF.Abs(v);
                    if (abs > maxAbs) maxAbs = abs;
                    sum += v;
                }
                mono[i] = sum / channels;
            }
            windows.Add(mono);
        }

        if (windows.Count == 0)
        {
            return new AudioSpectrumReport(sampleRate, -96, 0, false, false,
                "File quá ngắn để phân tích phổ tần.", new double[BandCount]);
        }

        return AnalyzeWindows(windows, sampleRate, maxAbs);
    }

    public static AudioSpectrumReport AnalyzeWindows(IReadOnlyList<float[]> windows, int sampleRate, float peakAbs)
    {
        int half = FftSize / 2;
        var avgPower = new double[half];
        var buffer = new Complex[FftSize];

        foreach (float[] win in windows)
        {
            int len = Math.Min(win.Length, FftSize);
            for (int i = 0; i < FftSize; i++)
            {
                double hann = 0.5 * (1.0 - Math.Cos(2.0 * Math.PI * i / (FftSize - 1)));
                double sample = i < len ? win[i] : 0.0;
                buffer[i] = new Complex(sample * hann, 0.0);
            }
            FftInPlace(buffer);
            for (int k = 0; k < half; k++)
            {
                double mag = buffer[k].Magnitude / FftSize;
                avgPower[k] += mag * mag;
            }
        }

        double binHz = (double)sampleRate / FftSize;
        var meanPower = new double[half];
        double refDb = -120.0;
        for (int k = 1; k < half; k++)
        {
            double p = avgPower[k] / windows.Count;
            meanPower[k] = p;
            double db = p > 1e-18 ? 10.0 * Math.Log10(p) : -120.0;
            double hz = k * binHz;
            if (hz >= 200 && hz <= 6000 && db > refDb)
            {
                refDb = db;
            }
        }

        double BandAverage(double lowHz, double highHz)
        {
            int b0 = Math.Clamp((int)(lowHz / binHz), 1, half - 1);
            int b1 = Math.Clamp((int)(highHz / binHz), b0, half - 1);
            double sum = 0;
            int n = 0;
            for (int k = b0; k <= b1; k++)
            {
                sum += meanPower[k];
                n++;
            }
            double avg = n > 0 ? sum / n : 0;
            return avg > 1e-18 ? 10.0 * Math.Log10(avg) : -120.0;
        }

        // Estimate spectral cutoff using a 62 dB dynamic floor below vocal/mid reference.
        double threshold = Math.Max(-96.0, refDb - 58.0);
        double nyquistKhz = sampleRate / 2000.0;
        double cutoffKhz = 0;
        for (double khz = nyquistKhz - 0.5; khz >= 2.0; khz -= 0.5)
        {
            if (BandAverage((khz - 0.5) * 1000.0, khz * 1000.0) >= threshold)
            {
                cutoffKhz = khz;
                break;
            }
        }

        double midHighDb = BandAverage(8000, 14000);
        double above16kDb = BandAverage(16500, Math.Min(20500, sampleRate / 2.0 - 200));
        double above22kDb = sampleRate > 48000 ? BandAverage(22500, Math.Min(40000, sampleRate / 2.0 - 500)) : -120.0;

        bool likelyUpscaled = cutoffKhz > 0 && cutoffKhz <= 16.5 && (midHighDb - above16kDb) > 22.0;
        bool trueHiRes = sampleRate > 48000 && cutoffKhz >= 22.5 && above22kDb >= threshold;
        double peakDb = peakAbs > 1e-6f ? 20.0 * Math.Log10(peakAbs) : -96.0;

        string verdict = likelyUpscaled
            ? $"Nghi ngờ Upscale từ file nén (cắt đột ngột ở ~{cutoffKhz:0.#} kHz)"
            : trueHiRes
                ? $"Hi-Res Lossless thật · dải tần mở tới ~{cutoffKhz:0.#} kHz"
                : sampleRate > 48000
                    ? $"CD-grade Lossless (~{cutoffKhz:0.#} kHz, ít năng lượng siêu âm >22 kHz)"
                    : $"Lossless chuẩn CD · dải tần mở tới ~{cutoffKhz:0.#} kHz";

        var bands = new double[BandCount];
        double maxFreq = Math.Min(sampleRate / 2.0, sampleRate > 48000 ? 32000.0 : 22050.0);
        for (int b = 0; b < BandCount; b++)
        {
            double lo = maxFreq * b / BandCount;
            double hi = maxFreq * (b + 1) / BandCount;
            double db = BandAverage(Math.Max(60, lo), Math.Max(120, hi));
            bands[b] = Math.Clamp((db - (refDb - 65.0)) / 65.0, 0.05, 1.0);
        }

        return new AudioSpectrumReport(sampleRate, peakDb, cutoffKhz, likelyUpscaled, trueHiRes, verdict, bands);
    }

    private static void FftInPlace(Complex[] data)
    {
        int n = data.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) (data[i], data[j]) = (data[j], data[i]);
        }

        for (int len = 2; len <= n; len <<= 1)
        {
            double ang = -2.0 * Math.PI / len;
            var wlen = new Complex(Math.Cos(ang), Math.Sin(ang));
            for (int i = 0; i < n; i += len)
            {
                var w = Complex.One;
                int half = len >> 1;
                for (int j = 0; j < half; j++)
                {
                    Complex u = data[i + j];
                    Complex v = data[i + j + half] * w;
                    data[i + j] = u + v;
                    data[i + j + half] = u - v;
                    w *= wlen;
                }
            }
        }
    }
}
