using System.Diagnostics;
using System.Runtime.InteropServices;
using Aurelia.Audio;
using NAudio.Wave;
using Xunit;
using Xunit.Abstractions;

namespace Aurelia.Tests;

[Collection("Default audio device")]
public sealed class AudioOutputDiagnosticsTests(ITestOutputHelper log)
{
    [Fact]
    public void ExclusivePreferenceCanBeSetBeforeOpeningAFile()
    {
        using var player = new LocalPlayer();
        Assert.False(player.PreferExclusive);
        player.SetPreferExclusive(true);
        Assert.True(player.PreferExclusive);
        Assert.False(player.HasPlaybackSession);
    }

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
            using var player = new WasapiPlayerBuilder().WithExclusiveMode().WithPollingSync().WithLatency(50).Build();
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

    [MeasureExclusiveFact]
    public async Task SwitchExclusiveModesSeekAndReopenWithoutLosingPlayback()
    {
        using var directory = TestAudioDirectory.Create();
        string wav = directory.WriteSilentWave("silence.wav", new WaveFormat(44100, 16, 2));
        var unknownEncoding = (WaveFormatEncoding)0x1234;
        string unsupported = directory.WriteSilentWave("unsupported.wav",
            WaveFormat.CreateCustomFormat(unknownEncoding, 44100, 2, 176400, 4, 16));
        using (var unsupportedReader = new WaveFileReader(unsupported))
        {
            Assert.Equal(unknownEncoding, unsupportedReader.WaveFormat.Encoding);
        }
        string flac = Environment.GetEnvironmentVariable(LocalPlaybackTests.FixtureVariable) ??
            throw new InvalidOperationException("Set AURELIA_SMOKE_FLAC for the switching trial.");
        var capabilities = AudioOutputDiagnostics.ReadDefault();

        using var player = new LocalPlayer();
        player.Open(wav);
        Assert.Equal(PlaybackMode.Shared, player.Track!.OutputMode);
        player.Seek(TimeSpan.FromSeconds(1));
        player.TogglePlayback();
        await WaitForPlaybackAsync(TimeSpan.FromSeconds(1));
        var sharedTrack = player.Track;
        player.SetPreferExclusive(true);
        Assert.True(player.PreferExclusive);
        Assert.Same(sharedTrack, player.Track);
        Assert.True(player.IsOutputModeChangePending);
        var playingShared = player.GetSnapshot();
        Assert.True(playingShared.IsPlaying);
        await WaitForPlaybackAsync(playingShared.Position);
        player.Seek(TimeSpan.FromSeconds(2));
        await WaitForPlaybackAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(PlaybackMode.Shared, player.Track!.OutputMode);
        Assert.True(player.IsOutputModeChangePending);
        player.TogglePlayback();
        var paused = player.GetSnapshot();
        Assert.False(paused.IsPlaying);
        player.TogglePlayback();
        Assert.False(player.IsOutputModeChangePending);
        await WaitForPlaybackAsync(paused.Position);
        var mode44 = CheckMode(44100);
        player.Seek(TimeSpan.FromSeconds(2));
        await WaitForPlaybackAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(mode44, CheckMode(44100));

        TimeSpan end = player.Track!.Duration;
        player.Seek(end - TimeSpan.FromMilliseconds(200));
        var completion = Stopwatch.StartNew();
        TimeSpan lastRendered = TimeSpan.Zero;
        var ended = player.GetSnapshot();
        while (ended.IsPlaying && completion.Elapsed < TimeSpan.FromSeconds(4))
        {
            lastRendered = ended.Position;
            await Task.Delay(10);
            ended = player.GetSnapshot();
        }
        Assert.Null(ended.Error);
        Assert.False(ended.IsPlaying);
        Assert.Equal(end, ended.Position);
        Assert.True(lastRendered >= end - TimeSpan.FromMilliseconds(60), $"Last render clock before EOF: {lastRendered}.");
        player.TogglePlayback();
        await WaitForPlaybackAsync(TimeSpan.Zero);
        Assert.True(player.GetSnapshot().Position < TimeSpan.FromSeconds(1));

        var beforeFailedOpen = player.GetSnapshot().Position;
        Assert.NotNull(Record.Exception(() => player.Open(unsupported)));
        Assert.Equal(Path.GetFileName(wav), player.Track!.FileName);
        Assert.Equal(mode44, CheckMode(44100));
        await WaitForPlaybackAsync(beforeFailedOpen);

        player.Open(flac);
        Assert.False(player.GetSnapshot().IsPlaying);
        Assert.Equal(TimeSpan.Zero, player.GetSnapshot().Position);
        var mode96 = CheckMode(96000);
        if (capabilities.ExclusiveFormats.Single(row => row.Input is { SampleRate: 96000, ContainerBits: 24 }).Output is null)
        {
            Assert.Equal(PlaybackMode.Shared, mode96);
            Assert.Equal(ExclusiveFallbackReason.UnsupportedFormat, player.Track!.Fallback!.Reason);
        }

        player.Open(wav);
        Assert.Equal(mode44, CheckMode(44100));
        player.TogglePlayback();
        await WaitForPlaybackAsync(TimeSpan.Zero);
        var before = player.GetSnapshot().Position;
        var exclusiveTrack = player.Track;
        player.SetPreferExclusive(false);
        Assert.Same(exclusiveTrack, player.Track);
        Assert.True(player.IsOutputModeChangePending);
        await WaitForPlaybackAsync(before);
        player.TogglePlayback();
        var pausedBeforeShared = player.GetSnapshot();
        player.TogglePlayback();
        Assert.False(player.IsOutputModeChangePending);
        Assert.Equal(PlaybackMode.Shared, player.Track!.OutputMode);
        Assert.Null(player.Track.Fallback);
        await WaitForPlaybackAsync(pausedBeforeShared.Position);

        PlaybackMode CheckMode(int sampleRate)
        {
            var track = Assert.IsType<TrackDetails>(player.Track);
            Assert.Equal(sampleRate, track.Output.SampleRate);
            Assert.Equal(track.OutputMode == PlaybackMode.Shared, track.Fallback is not null);
            log.WriteLine($"{track.OutputDeviceName} | {sampleRate} Hz | {track.OutputMode} {track.Fallback}");
            return track.OutputMode;
        }

        async Task WaitForPlaybackAsync(TimeSpan start)
        {
            var clock = Stopwatch.StartNew();
            while (clock.Elapsed < TimeSpan.FromSeconds(4))
            {
                var snapshot = player.GetSnapshot();
                Assert.Null(snapshot.Error);
                if (snapshot.IsPlaying && snapshot.Position > start + TimeSpan.FromMilliseconds(100))
                {
                    return;
                }

                await Task.Delay(10);
            }

            throw new TimeoutException($"Playback did not resume from {start}.");
        }
    }

    private sealed class TestAudioDirectory(DirectoryInfo location) : IDisposable
    {
        public static TestAudioDirectory Create() => new(Directory.CreateTempSubdirectory("aurelia-exclusive-"));

        public string WriteSilentWave(string name, WaveFormat format)
        {
            string path = Path.Combine(location.FullName, name);
            using var writer = new WaveFileWriter(path, format);
            byte[] second = new byte[format.AverageBytesPerSecond];
            for (int index = 0; index < 6; index++)
            {
                writer.Write(second, 0, second.Length);
            }
            return path;
        }

        public void Dispose() => location.Delete(recursive: true);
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
