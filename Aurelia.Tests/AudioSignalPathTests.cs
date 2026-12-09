using Aurelia.App;
using Aurelia.Audio;
using Xunit;

namespace Aurelia.Tests;

public sealed class AudioSignalPathTests
{
    private static readonly TrackFormat Pcm96 = new(96000, 24, 2, "Pcm") { ContainerBits = 32 };
    private static readonly TrackFormat Mix48 = new(48000, 32, 2, "IeeeFloat");
    private static readonly TrackDetails Track = new("mau.flac", TimeSpan.FromSeconds(8),
        new(96000, 24, 2, "FLAC"), Pcm96, Pcm96, Mix48) { OutputDeviceName = "DAC thử" };

    [Fact]
    public void SharedAttributesTheRateChangeToTheWindowsMixer()
    {
        var path = AudioSignalPath.Describe(Track, hasSession: true, suspended: false);

        Assert.Equal(AudioSignalStatus.Resampled, path.Status);
        Assert.True(path.HiRes);
        Assert.Equal("WASAPI Shared", path.OutputLabel);
        Assert.Equal("Shared · đổi tần số", path.ChipLabel);
        Assert.Contains("96 kHz → 48 kHz", path.Detail);
        Assert.Equal(
            ["File nguồn", "PCM giải mã", "EQ tham số (PEQ)", "WASAPI Shared", "Bộ trộn Windows", "Thiết bị phát"],
            path.Steps.Select(row => row.Title));
        Assert.Contains("96 kHz", path.Steps.Single(row => row.Title == "WASAPI Shared").Detail);
        Assert.Equal("DAC thử", path.Steps[^1].Detail);
    }

    [Fact]
    public void SharedAtTheSameRateStillUsesTheMixerAndExplainsExclusiveFallback()
    {
        var track = Track with
        {
            Mix = Mix48 with { SampleRate = 96000 },
            Fallback = new(ExclusiveFallbackReason.UnsupportedFormat)
        };
        var path = AudioSignalPath.Describe(track, hasSession: true, suspended: false);

        Assert.Equal(AudioSignalStatus.Shared, path.Status);
        Assert.Equal("Shared · giữ tần số", path.ChipLabel);
        Assert.DoesNotContain("→", path.Detail);
        Assert.Contains("không hỗ trợ", path.Fallback);
        Assert.Contains(path.Steps, row => row.Title == "Bộ trộn Windows");
    }

    [Fact]
    public void MatchingPcmNeedsExclusiveAndUnchangedPcmFormats()
    {
        var path = AudioSignalPath.Describe(Track with { OutputMode = PlaybackMode.Exclusive }, true, false);

        Assert.Equal(AudioSignalStatus.MatchingPcm, path.Status);
        Assert.Equal("Bit-perfect", path.ChipLabel);
        Assert.DoesNotContain(path.Steps, row => row.Title == "Bộ trộn Windows");

        var converted = AudioSignalPath.Describe(Track with
        {
            OutputMode = PlaybackMode.Exclusive,
            Output = Pcm96 with { ContainerBits = 24, Channels = 1 }
        }, true, false);
        Assert.Equal(AudioSignalStatus.Exclusive, converted.Status);
        Assert.Contains(converted.Steps, row => row.Title == "Thích ứng định dạng" && row.Detail.Contains("1 kênh"));
    }

    [Fact]
    public void LivePeqShowsItsFormatAndPreampEvenInExclusive()
    {
        var float96 = Mix48 with { SampleRate = 96000 };
        var path = AudioSignalPath.Describe(Track with
        {
            OutputMode = PlaybackMode.Exclusive,
            IsEqualized = true,
            EqualizerPreampDb = -6,
            WasapiInput = float96,
            Output = float96
        }, true, false);

        Assert.Equal(AudioSignalStatus.Dsp, path.Status);
        Assert.Equal("DSP", path.ChipLabel);
        var peq = Assert.Single(path.Steps, row => row.Title == "EQ tham số (PEQ)");
        Assert.Contains("Preamp -6 dB", peq.Detail);
        Assert.Contains("PCM float", peq.Detail);
    }

    [Fact]
    public void MissingOrSuspendedOutputDoesNotReportAnOldWasapiPath()
    {
        var track = Track with { OutputMode = PlaybackMode.Exclusive, IsEqualized = true };
        var path = AudioSignalPath.Describe(track, hasSession: false, suspended: true);

        Assert.Equal(AudioSignalStatus.Suspended, path.Status);
        Assert.Equal(["File nguồn", "PCM giải mã"], path.Steps.Select(row => row.Title));
        Assert.Null(path.Fallback);
        Assert.Equal(AudioSignalStatus.NoOutput, AudioSignalPath.Describe(track, false, false).Status);
        Assert.Empty(AudioSignalPath.Describe(null, false, false).Steps);
    }

    [Theory]
    [InlineData(16, 44100, false, "CD Quality")]
    [InlineData(24, 44100, true, "Hi-Res")]
    [InlineData(16, 48000, true, "Hi-Res")]
    [InlineData(16, 22050, false, null)]
    public void QualityBadgeAndDriveFilterUseTheSameRule(int bits, int rate, bool highResolution, string? label)
    {
        var format = new TrackFormat(rate, bits, 2, "FLAC");
        var drive = new Aurelia.App.Drive.DriveAudioFormat(bits, rate, null);
        Assert.Equal(highResolution, drive.IsHiRes);
        Assert.Equal(highResolution, AudioSignalPath.Describe(Track with { Source = format }, true, false).HiRes);
        Assert.Equal(label, format.QualityBadge);
    }
}
