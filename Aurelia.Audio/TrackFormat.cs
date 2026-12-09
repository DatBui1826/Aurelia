using System.Buffers.Binary;
using NAudio.Wave;

namespace Aurelia.Audio;

public sealed record TrackFormat(int SampleRate, int BitsPerSample, int Channels, string Encoding)
{
    public int ContainerBits { get; init; } = BitsPerSample;
    public static bool IsHighResolution(int bits, int rate) => bits >= 24 || rate > 44100;
    public string? QualityBadge => IsHighResolution(BitsPerSample, SampleRate) ? "Hi-Res" :
        BitsPerSample == 16 && SampleRate == 44100 && Channels == 2 ? "CD Quality" : null;

    public static TrackFormat ReadFlac(Stream file) => ReadFlac(file, out _);

    public static TrackFormat ReadFlac(Stream file, out TimeSpan? duration)
    {
        Span<byte> header = stackalloc byte[42];
        file.ReadExactly(header);
        if (!header[..4].SequenceEqual("fLaC"u8) || (header[4] & 0x7f) != 0 ||
            !header.Slice(5, 3).SequenceEqual(new byte[] { 0, 0, 34 }))
        {
            throw new InvalidDataException("The FLAC STREAMINFO block is missing or invalid.");
        }

        uint fields = BinaryPrimitives.ReadUInt32BigEndian(header[18..]);
        int sampleRate = (int)(fields >> 12);
        int channels = (int)((fields >> 9) & 7) + 1;
        int bitsPerSample = (int)((fields >> 4) & 31) + 1;
        if (sampleRate == 0 || bitsPerSample < 4)
        {
            throw new InvalidDataException("Invalid FLAC sample rate or bit depth.");
        }

        long totalSamples = (long)(BinaryPrimitives.ReadUInt64BigEndian(header[18..]) & 0xFFFFFFFFFUL);
        duration = totalSamples == 0 ? null : TimeSpan.FromSeconds((double)totalSamples / sampleRate);
        return new TrackFormat(sampleRate, bitsPerSample, channels, "FLAC");
    }

    internal static TrackFormat FromWaveFormat(WaveFormat format, string? name = null)
    {
        var extensible = format as WaveFormatExtensible;
        int validBits = extensible is { ValidBitsPerSample: > 0 } ?
            extensible.ValidBitsPerSample : format.BitsPerSample;
        var encoding = extensible?.ToStandardWaveFormat().Encoding ?? format.Encoding;
        return new TrackFormat(format.SampleRate, validBits, format.Channels, name ?? encoding.ToString())
        {
            ContainerBits = format.BitsPerSample
        };
    }
}
