using System.Diagnostics;
using System.Runtime.InteropServices;
using Aurelia.Audio;
using NAudio.Wave;
using Xunit;
using Xunit.Abstractions;

namespace Aurelia.Tests;

public sealed class AudioOutputDiagnosticsTests(ITestOutputHelper log)
{
    [DefaultAudioDeviceFact]
    public void ProbeNamesTheSameDeviceAndDistinguishesValidBitsFromContainerBits()
    {
        using var player = new LocalPlayer();
        player.Open(Environment.GetEnvironmentVariable(LocalPlaybackTests.FixtureVariable)!);
        var track = Assert.IsType<TrackDetails>(player.Track);
        var report = AudioOutputDiagnostics.ReadDefault();

        Assert.False(string.IsNullOrWhiteSpace(report.DeviceName));
        Assert.Equal(track.OutputDeviceName, report.DeviceName);
        Assert.Equal(track.Mix, report.SharedMix);
        log.WriteLine($"{report.DeviceName} | Shared stream {track.Output.Encoding} {track.Output.BitsPerSample} bit " +
            $"{track.Output.SampleRate} Hz | mixer {report.SharedMix.Encoding} {report.SharedMix.BitsPerSample} bit {report.SharedMix.SampleRate} Hz");
        Assert.Contains(report.ExclusiveFormats, row => row.Input is
            { SampleRate: 96000, BitsPerSample: 24, ContainerBits: 32, Encoding: nameof(WaveFormatEncoding.Pcm) });
        Assert.Contains(report.ExclusiveFormats, row => row.Input is
            { SampleRate: 96000, BitsPerSample: 32, Encoding: nameof(WaveFormatEncoding.IeeeFloat) });
        Assert.All(report.ExclusiveFormats, row =>
        {
            if (row.Output is { } output)
            {
                Assert.Equal(row.Input.SampleRate, output.SampleRate);
            }
        });
    }

    [DefaultAudioDeviceFact]
    public void MeasurePcmBeforeWasapiWithAndWithoutPreamp()
    {
        string path = Environment.GetEnvironmentVariable(LocalPlaybackTests.FixtureVariable)!;
        using var original = new MediaFoundationReader(path);
        using var filtered = new MediaFoundationReader(path);
        IWaveProvider bypass = new ParametricEqualizer(0, []).CreateOutput(original);
        IWaveProvider preamp = new ParametricEqualizer(-6, []).CreateOutput(filtered);
        Assert.Same(original, bypass);
        Assert.Equal(96000, preamp.WaveFormat.SampleRate);
        Assert.Equal(WaveFormatEncoding.IeeeFloat, preamp.WaveFormat.Encoding);

        float[] reference = ReadSamples(bypass, 96000);
        float[] processed = ReadSamples(preamp, reference.Length);
        Assert.Equal(96000, reference.Length);
        Assert.Equal(reference.Length, processed.Length);
        Assert.True(reference.Any(sample => sample != 0), "The measurement fixture must contain a signal.");
        double gainDb = 10 * Math.Log10(processed.Sum(sample => (double)sample * sample) /
            reference.Sum(sample => (double)sample * sample));
        Assert.InRange(gainDb, -6.001, -5.999);
        Assert.All(processed, sample => Assert.True(float.IsFinite(sample) && Math.Abs(sample) < 1));
        log.WriteLine($"PCM bypass preserves the original provider. {reference.Length:N0} channel samples; preamp {gainDb:F4} dB; peak {processed.Max(sample => Math.Abs(sample)):F6} FS.");
    }

    [MeasureExclusiveFact]
    public async Task MeasureExclusivePlaybackOnDefaultDevice()
    {
        foreach (WaveFormat input in AudioOutputDiagnostics.CreateProbeFormats())
        {
            using var player = new WasapiPlayerBuilder().WithExclusiveMode().WithLatency(50).Build();
            string label = Describe(input);
            var capability = player.GetPlaybackCapability(input);
            if (!capability.Supported)
            {
                log.WriteLine($"{player.DeviceFriendlyName} | {label} | unsupported at source sample rate");
                continue;
            }

            string planned = Describe(capability.OutputFormat);
            try
            {
                player.Init(new SilenceProvider(input));
            }
            catch (COMException exception)
            {
                log.WriteLine($"{player.DeviceFriendlyName} | {label} -> {planned} | Windows refused to open stream (0x{exception.HResult:X8})");
                continue;
            }

            Assert.Equal(input.SampleRate, player.OutputWaveFormat.SampleRate);
            var stopped = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
            player.PlaybackStopped += (_, args) => stopped.TrySetResult(args.Exception);
            var stopwatch = Stopwatch.StartNew();
            player.Play();
            double renderedMs = 0;
            while (stopwatch.Elapsed < TimeSpan.FromSeconds(3))
            {
                if (stopped.Task.IsCompleted)
                {
                    throw new InvalidOperationException("The exclusive stream stopped before rendering.", await stopped.Task);
                }

                renderedMs = player.GetPosition() * 1000d / player.OutputWaveFormat.AverageBytesPerSecond;
                if (renderedMs >= 100)
                {
                    break;
                }

                await Task.Delay(10);
            }

            Assert.True(renderedMs >= 100, "The exclusive audio clock did not advance by 100 ms.");
            log.WriteLine($"{player.DeviceFriendlyName} | {label} -> {Describe(player.OutputWaveFormat)} | rendered {renderedMs:F1} ms in {stopwatch.Elapsed.TotalMilliseconds:F1} ms");
        }
    }

    private static float[] ReadSamples(IWaveProvider input, int count)
    {
        var samples = input.ToSampleProvider();
        float[] data = new float[count];
        int total = 0;
        while (total < data.Length)
        {
            int read = samples.Read(data.AsSpan(total));
            if (read == 0)
            {
                break;
            }
            total += read;
        }
        return data[..total];
    }

    private static string Describe(WaveFormat format)
    {
        var extended = format as WaveFormatExtensible;
        int validBits = extended?.ValidBitsPerSample ?? format.BitsPerSample;
        var encoding = extended?.ToStandardWaveFormat().Encoding ?? format.Encoding;
        return $"{encoding} {validBits}/{format.BitsPerSample} bit {format.SampleRate} Hz {format.Channels} ch";
    }
}

[AttributeUsage(AttributeTargets.Method)]
internal sealed class MeasureExclusiveFactAttribute : FactAttribute
{
    public MeasureExclusiveFactAttribute()
    {
        if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("AURELIA_MEASURE_EXCLUSIVE") != "1")
        {
            Skip = "Set AURELIA_MEASURE_EXCLUSIVE=1 and run this case alone to open the default endpoint briefly with silent input.";
        }
    }
}
