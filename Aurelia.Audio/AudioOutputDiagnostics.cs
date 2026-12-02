using NAudio.Wave;

namespace Aurelia.Audio;

public sealed record ExclusiveFormatProbe(TrackFormat Input, TrackFormat? Output);

public sealed record AudioOutputReport(string? DeviceName, TrackFormat SharedMix,
    IReadOnlyList<ExclusiveFormatProbe> ExclusiveFormats);

public static class AudioOutputDiagnostics
{
    // Identical inputs for the app's probe and the opt-in playback measurements.
    public static IReadOnlyList<WaveFormat> CreateProbeFormats() =>
    [
        new WaveFormat(44100, 16, 2),
        new WaveFormat(96000, 24, 2),
        new WaveFormatExtensible(96000, 32, 2, useIeeeFloat: false, validBitsPerSample: 24,
            channelMask: Speakers.FrontLeft | Speakers.FrontRight),
        WaveFormat.CreateIeeeFloatWaveFormat(96000, 2)
    ];

    public static AudioOutputReport ReadDefault()
    {
        using var player = new WasapiPlayerBuilder().WithExclusiveMode().Build();
        var mix = TrackFormat.FromWaveFormat(player.DeviceMixFormat);
        var rows = CreateProbeFormats().Select(input =>
        {
            var capability = player.GetPlaybackCapability(input);
            var output = capability.Supported ? TrackFormat.FromWaveFormat(capability.OutputFormat) : null;
            return new ExclusiveFormatProbe(TrackFormat.FromWaveFormat(input), output);
        }).ToArray();

        return new AudioOutputReport(player.DeviceFriendlyName, mix, Array.AsReadOnly(rows));
    }
}
