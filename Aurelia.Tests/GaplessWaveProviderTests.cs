using Aurelia.Audio;
using NAudio.Wave;
using Xunit;

namespace Aurelia.Tests;

public sealed class GaplessWaveProviderTests
{
    [Fact]
    public void ChainsMatchingFormatsWithoutGapAndReportsTransitionByteOffset()
    {
        var format = new WaveFormat(44100, 16, 2);
        byte[] trackA = [1, 2, 3, 4, 5, 6];
        byte[] trackB = [10, 20, 30, 40];

        bool callbackFired = false;
        var provider = new GaplessWaveProvider(new MemoryWaveProvider(format, trackA), () => callbackFired = true);
        Assert.True(provider.TryStageNext(new MemoryWaveProvider(format, trackB)));

        // Different sample rate must be rejected
        Assert.False(provider.TryStageNext(new MemoryWaveProvider(new WaveFormat(48000, 16, 2), trackB)));

        byte[] output = new byte[12];
        int read = provider.Read(output, 0, output.Length);

        Assert.Equal(10, read);
        Assert.Equal([1, 2, 3, 4, 5, 6, 10, 20, 30, 40], output[..read]);
        Assert.True(provider.Transitioned);
        Assert.True(callbackFired);
        Assert.Equal(6, provider.TransitionByteOffset);
        Assert.Null(provider.TakeUnusedNext());
    }

    [Fact]
    public void TakeUnusedNextRemovesStagedProviderBeforeTransition()
    {
        var format = new WaveFormat(44100, 16, 2);
        var next = new MemoryWaveProvider(format, [7, 8]);
        var provider = new GaplessWaveProvider(new MemoryWaveProvider(format, [1, 2, 3, 4]));

        Assert.True(provider.TryStageNext(next));
        var taken = provider.TakeUnusedNext();
        Assert.Same(next, taken);

        byte[] buf = new byte[8];
        int read = provider.Read(buf, 0, buf.Length);
        Assert.Equal(4, read);
        Assert.False(provider.Transitioned);
    }

    private sealed class MemoryWaveProvider(WaveFormat format, byte[] data) : IWaveProvider
    {
        private int _offset;
        public WaveFormat WaveFormat => format;

        public int Read(Span<byte> buffer)
        {
            int copy = Math.Min(buffer.Length, data.Length - _offset);
            data.AsSpan(_offset, copy).CopyTo(buffer);
            _offset += copy;
            return copy;
        }
    }
}
