using Aurelia.App;
using Aurelia.Audio;
using Xunit;

namespace Aurelia.Tests;

public sealed class EqPresetTests
{
    [Fact]
    public void AutoEqStyleFilePreservesAllTenBandsAndRoundTrips()
    {
        string input = """
            # Synthetic AutoEq-style preset
            Preamp: -5.4 dB
            Filter 1: ON LSC Fc 110 Hz Gain 2.2 dB Q 0.70
            Filter 2: ON PK Fc 215 Hz Gain -4.1 dB Q 0.61
            Filter 3: ON PK Fc 6200 Hz Gain 5.3 dB Q 0.98
            Filter 4: ON PK Fc 1.700 Hz Gain 2,3 dB Q 1,88
            Filter 5: ON PK Fc 2910 Hz Gain -3.1 dB Q 4.46
            Filter 6: ON HSC Fc 9900 Hz Gain -2.8 dB Q 0.70
            Filter 7: ON PK Fc 793 Hz Gain 0.8 dB Q 2.50
            Filter 8: ON PK Fc 430 Hz Gain -0.8 dB Q 1.83
            Filter 9: ON PK Fc 200 Hz Gain 0.4 dB Q 2.30
            Filter 10: ON PK Fc 120 Hz Gain -0.3 dB Q 2.35
            Filter 11: OFF None
            """;

        var preset = EqPresetText.Parse(input);
        Assert.Equal(-5.4f, preset.PreampDb);
        Assert.Equal(10, preset.Bands.Count);
        Assert.Equal(new EqBand(110, 2.2f, 0.7f, EqFilterType.LowShelf), preset.Bands[0]);
        Assert.Equal(new EqBand(1700, 2.3f, 1.88f), preset.Bands[3]);
        Assert.Equal(EqFilterType.HighShelf, preset.Bands[5].Type);

        var reopened = EqPresetText.Parse(EqPresetText.Format(preset));
        Assert.Equal(preset.PreampDb, reopened.PreampDb);
        Assert.Equal(preset.Bands, reopened.Bands);
    }

    [Fact]
    public void ExportDisambiguatesFractionalFrequencyFromThousandsNotation()
    {
        var preset = new ParametricEqualizer(0, [new EqBand(1000.125f, 1, 1)]);
        string exported = EqPresetText.Format(preset);
        Assert.Contains("Fc 1000.1250 Hz", exported);
        Assert.Equal(preset.Bands, EqPresetText.Parse(exported).Bands);
    }

    [Theory]
    [InlineData("Preamp: -23,9 dB\nPreamp: -0.1 dB")]
    [InlineData("Preamp: -0.1 dB\nPreamp: -16.1 dB\nPreamp: -7.8 dB")]
    public void MultiplePreampsAreAddedBeforeCheckingTheRange(string text)
    {
        var preset = EqPresetText.Parse(text);
        Assert.Equal(-24f, preset.PreampDb);
        Assert.Empty(preset.Bands);
    }

    [Fact]
    public void AutoEqGainRangeIsSupportedWithoutClamping()
    {
        var preset = EqPresetText.Parse("Preamp: -20 dB\nFilter: ON PK Fc 900 Hz Gain 20 dB Q 1\n" +
            "Filter: ON HSC Fc 2000 Hz Gain -20 dB Q 1");
        Assert.Equal(20f, preset.Bands[0].GainDb);
        Assert.Equal(-20f, preset.Bands[1].GainDb);
    }

    [Theory]
    [InlineData("Include: other.txt")]
    [InlineData("Channel: L")]
    [InlineData("GraphicEQ: 20 0; 1000 -3")]
    [InlineData("Filter 1: ON LS Fc 90 Hz Gain 3 dB Q 0.7")]
    [InlineData("Filter 1: ON PK Fc 90 Hz Gain 3 dB Q 0")]
    public void UnsupportedOrInvalidLinesRejectTheWholePreset(string command)
    {
        var error = Assert.Throws<InvalidDataException>(() => EqPresetText.Parse($"Preamp: -4 dB\n{command}"));
        Assert.Contains("Dòng 2", error.Message);
    }

    [Fact]
    public void BandLimitRejectsExtraFiltersWithoutTruncation()
    {
        var text = string.Join('\n', Enumerable.Repeat("Filter: ON PK Fc 900 Hz Gain 1 dB Q 1",
            ParametricEqualizer.MaxBands + 1));
        Assert.Throws<InvalidDataException>(() => EqPresetText.Parse(text));
    }

    [Fact]
    public void SQLitePresetsSurviveReopeningAndDuplicatesRequireExplicitUpdate()
    {
        string directory = Directory.CreateTempSubdirectory("aurelia-eq-").FullName;
        try
        {
            string path = Path.Combine(directory, "library.db");
            var original = new ParametricEqualizer(-6, [new EqBand(120, 3, 1)]);
            var replacement = new ParametricEqualizer(-3, [new EqBand(120, 3, 1, EqFilterType.LowShelf)]);
            Assert.True(new EqPresetStore(path).Save("  Nghe tối  ", original));
            var reopened = new EqPresetStore(path);
            Assert.False(reopened.Save("NGHE TỐI", replacement));
            Assert.Equal(-6f, EqPresetText.Parse(Assert.Single(reopened.ReadAll()).Text).PreampDb);
            var source = Assert.Single(AutoEqCatalog.Search("hexa"));
            Assert.True(reopened.Save("Nghe tối", replacement, update: true, source: source));
            Assert.False(reopened.Save("Khác", original, update: true));
            var saved = Assert.Single(new EqPresetStore(path).ReadAll());
            Assert.Equal("Nghe tối", saved.Name);
            Assert.Equal(replacement.Bands, EqPresetText.Parse(saved.Text).Bands);
            Assert.Same(source, AutoEqCatalog.ReadSource(saved.Text));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
