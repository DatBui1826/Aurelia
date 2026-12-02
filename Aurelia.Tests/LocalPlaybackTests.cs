using System.Diagnostics;
using Aurelia.Audio;
using Xunit;

namespace Aurelia.Tests;

public sealed class LocalPlaybackTests
{
    internal const string FixtureVariable = "AURELIA_SMOKE_FLAC";

    [DefaultAudioDeviceFact]
    public async Task RenderedClockSupportsResumeSeekAndReplayOnTheDefaultDevice()
    {
        using var player = new LocalPlayer();
        player.Open(Environment.GetEnvironmentVariable(FixtureVariable)!);
        var track = Assert.IsType<TrackDetails>(player.Track);
        Assert.Equal(new TrackFormat(96000, 24, 2, "FLAC"), track.Source);
        Assert.True(track.Duration >= TimeSpan.FromSeconds(5), "Use a FLAC sample at least five seconds long.");

        player.TogglePlayback();
        await WaitForAsync(state => state.IsPlaying && state.Position >= TimeSpan.FromMilliseconds(120));
        player.TogglePlayback();
        await Task.Delay(350);
        var paused = Read();
        Assert.False(paused.IsPlaying);
        await Task.Delay(150);
        Assert.Equal(paused.Position, Read().Position);

        var middle = track.Duration / 2;
        player.Seek(middle);
        var pausedSeek = Read();
        Assert.False(pausedSeek.IsPlaying);
        Assert.InRange((pausedSeek.Position - middle).TotalMilliseconds, -100, 100);
        player.TogglePlayback();
        await WaitForAsync(state => state.IsPlaying &&
            state.Position > pausedSeek.Position + TimeSpan.FromMilliseconds(100));

        var earlier = TimeSpan.FromSeconds(1);
        player.Seek(earlier);
        await WaitForAsync(state => state.IsPlaying &&
            state.Position >= earlier + TimeSpan.FromMilliseconds(80) &&
            state.Position <= earlier + TimeSpan.FromMilliseconds(700));

        player.Seek(track.Duration - TimeSpan.FromMilliseconds(250));
        await WaitForAsync(state => !state.IsPlaying && state.Position == track.Duration);
        player.TogglePlayback();
        await WaitForAsync(state => state.IsPlaying && state.Position.TotalMilliseconds is > 30 and < 750);

        PlaybackSnapshot Read()
        {
            var state = player.GetSnapshot();
            Assert.Null(state.Error);
            return state;
        }

        async Task WaitForAsync(Func<PlaybackSnapshot, bool> condition)
        {
            var stopwatch = Stopwatch.StartNew();
            while (stopwatch.Elapsed < TimeSpan.FromSeconds(5))
            {
                if (condition(Read()))
                {
                    return;
                }

                await Task.Delay(10);
            }

            throw new TimeoutException($"The default device did not reach the expected playback state. Last state: {Read()}");
        }
    }
}

[AttributeUsage(AttributeTargets.Method)]
internal sealed class DefaultAudioDeviceFactAttribute : FactAttribute
{
    public DefaultAudioDeviceFactAttribute()
    {
        if (!OperatingSystem.IsWindows() ||
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(LocalPlaybackTests.FixtureVariable)))
        {
            Skip = "Set AURELIA_SMOKE_FLAC to a stereo 24-bit/96 kHz FLAC and use a Windows machine with audio output.";
        }
    }
}
