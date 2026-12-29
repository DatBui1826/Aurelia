using Aurelia.App;
using Aurelia.Audio;
using Xunit;

namespace Aurelia.Tests;

public sealed class AudioSpectrumAndStatsTests
{
    [Fact]
    public void SpectrumInspectorDistinguishesFullBandFromUpscaledSignal()
    {
        const int sr = 44100;
        const int n = 4096;

        // Full-band signal containing both 1 kHz and 19.5 kHz content -> true CD lossless
        var fullBand = new float[n];
        for (int i = 0; i < n; i++)
        {
            double t = (double)i / sr;
            fullBand[i] = (float)(0.4 * Math.Sin(2 * Math.PI * 1000 * t) +
                                  0.2 * Math.Sin(2 * Math.PI * 10000 * t) +
                                  0.15 * Math.Sin(2 * Math.PI * 19500 * t));
        }
        var losslessReport = AudioSpectrumInspector.AnalyzeWindows([fullBand], sr, 0.75f);
        Assert.False(losslessReport.LikelyUpscaled);
        Assert.True(losslessReport.CutoffKhz >= 19.0);
        Assert.Equal(12, losslessReport.NormalizedBands.Length);

        // Band-limited signal cut sharply below 16 kHz -> flagged as upscaled
        var bandLimited = new float[n];
        for (int i = 0; i < n; i++)
        {
            double t = (double)i / sr;
            bandLimited[i] = (float)(0.4 * Math.Sin(2 * Math.PI * 1000 * t) +
                                     0.25 * Math.Sin(2 * Math.PI * 11000 * t));
        }
        var upscaledReport = AudioSpectrumInspector.AnalyzeWindows([bandLimited], sr, 0.65f);
        Assert.True(upscaledReport.LikelyUpscaled);
        Assert.True(upscaledReport.CutoffKhz <= 16.5);
    }

    [Fact]
    public void LocalLibraryCacheRoundTripsAndInvalidatesByPath()
    {
        var dir = Directory.CreateTempSubdirectory("Aurelia.CacheTest.");
        try
        {
            var cache = new LocalLibraryCache(Path.Combine(dir.FullName, "library.db"));
            var track = new LocalFolderTrack(
                Path: @"E:\Music\test.flac",
                RelativePath: "test.flac",
                LastWriteTimeUtc: new DateTime(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc),
                TagTitle: "Ánh Đèn",
                Artist: "Ca Sĩ",
                Album: "Album Đêm",
                BitsPerSample: 24,
                SampleRate: 96000,
                Quality: "FLAC 24/96",
                DurationText: "4:12",
                GenreTags: "Indie\u001FAcoustic");

            cache.UpsertBatch([track]);
            var loaded = cache.ReadAll();
            Assert.True(loaded.TryGetValue(track.Path, out var hit));
            Assert.Equal("Ánh Đèn", hit!.TagTitle);
            Assert.Equal(["Indie", "Acoustic"], hit.Genres.ToArray());
            Assert.Equal(96000, hit.SampleRate);

            cache.Invalidate(track.Path);
            Assert.Empty(cache.ReadAll());
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public void ListeningStatsStoreAggregatesTopTracksAndArtistsOffline()
    {
        var dir = Directory.CreateTempSubdirectory("Aurelia.StatsTest.");
        try
        {
            var store = new ListeningStatsStore(Path.Combine(dir.FullName, "library.db"));
            store.Record(@"E:\Music\a.flac", "Bài A", "Nghệ Sĩ 1", 120, incrementPlayCount: true);
            store.Record(@"E:\Music\a.flac", "Bài A", "Nghệ Sĩ 1", 90, incrementPlayCount: true);
            store.Record(@"E:\Music\b.flac", "Bài B", "Nghệ Sĩ 2", 60, incrementPlayCount: true);

            var summary = store.ReadSummary();
            Assert.Equal(3, summary.TotalPlays);
            Assert.Equal(270, summary.TotalSeconds, precision: 1);
            Assert.Equal("Bài A", summary.TopTracks[0].Title);
            Assert.Equal(2, summary.TopTracks[0].PlayCount);
            Assert.Equal("Nghệ Sĩ 1", summary.TopArtists[0].Artist);

            store.Clear();
            Assert.Equal(0, store.ReadSummary().TotalPlays);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }
}
