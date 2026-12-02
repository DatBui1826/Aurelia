using System.Buffers.Binary;
using Aurelia.Audio;
using Xunit;

namespace Aurelia.Tests;

public class TrackFormatTests
{
    [Theory]
    [InlineData(44100, 16)]
    [InlineData(96000, 24)]
    public void ReadFlacReadsSourcePrecisionFromStreamInfo(int sampleRate, int bitsPerSample)
    {
        var header = new byte[42];
        "fLaC"u8.CopyTo(header);
        header[7] = 34;
        uint fields = ((uint)sampleRate << 12) | (1u << 9) | ((uint)(bitsPerSample - 1) << 4);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(18), fields);
        using var stream = new MemoryStream(header);

        Assert.Equal(new TrackFormat(sampleRate, bitsPerSample, 2, "FLAC"), TrackFormat.ReadFlac(stream));
    }

    [Fact]
    public void ReadFlacRejectsTruncatedStreamInfo()
    {
        using var stream = new MemoryStream("fLaC"u8.ToArray());

        Assert.Throws<EndOfStreamException>(() => TrackFormat.ReadFlac(stream));
    }
}
