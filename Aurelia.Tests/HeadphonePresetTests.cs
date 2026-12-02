using Aurelia.App;
using Aurelia.Audio;
using Xunit;

namespace Aurelia.Tests;

public sealed class HeadphonePresetTests
{
    [Fact]
    public void CatalogSearchKeepsAnalogAndUsbVariantsSeparate()
    {
        Assert.Equal(2, AutoEqCatalog.Search("TANCHJIM bunny").Count);
        var usb = Assert.Single(AutoEqCatalog.Search("bunny USB"));
        var analog = Assert.Single(AutoEqCatalog.Search("Bunny analog"));
        Assert.Contains("(USB)", usb.Model);
        Assert.NotEqual(usb.Settings.PreampDb, analog.Settings.PreampDb);
        Assert.Single(AutoEqCatalog.Search("moondrop chu ii"));
        Assert.Empty(AutoEqCatalog.Search("a model outside the catalog"));
    }

    [Fact]
    public void EveryBundledPresetHasTenBandsAndAResolvableSourceMarker()
    {
        var presets = AutoEqCatalog.Search("");
        Assert.Equal(8, presets.Count);
        Assert.All(presets, preset =>
        {
            Assert.Equal(10, preset.Settings.Bands.Count);
            Assert.False(string.IsNullOrWhiteSpace(preset.Measurement));
            Assert.Equal("github.com", preset.Source.Host);
            string exported = AutoEqCatalog.Format(preset.Settings, preset);
            Assert.Contains("Jaakko Pasanen", exported);
            Assert.Same(preset, AutoEqCatalog.ReadSource(exported));
            Assert.Equal(preset.Settings.Bands, EqPresetText.Parse(exported).Bands);
        });
    }

    [Fact]
    public void UndoRestoresBothPriorSettingsAndBypassState()
    {
        var first = Assert.Single(AutoEqCatalog.Search("hexa"));
        var second = Assert.Single(AutoEqCatalog.Search("bunny usb"));
        var bypassed = new EqSelection().Apply(first.Settings, first).Toggle();
        var changed = bypassed.Apply(second.Settings, second);
        Assert.Same(second.Settings, changed.Current.Active);
        var undone = changed.Undo();
        Assert.Null(undone.Current.Active);
        Assert.Same(first.Settings, undone.Current.Settings);
        Assert.Same(first, undone.Current.Source);
        Assert.Null(undone.Previous);
        Assert.Same(first.Settings, undone.Toggle().Current.Active);
    }

    [Fact]
    public async Task AuditionCanRestoreBypassAndAFailedSwapKeepsThePreviousDraft()
    {
        var candidate = new ParametricEqualizer(-5, [new EqBand(200, 2, 1)]);
        var changes = new List<ParametricEqualizer?>();
        bool fail = false;
        var audition = new EqAudition(null, settings =>
        {
            if (fail) throw new IOException("Audio stream unavailable");
            changes.Add(settings);
            return Task.CompletedTask;
        });

        await audition.ListenAsync(candidate);
        fail = true;
        await Assert.ThrowsAsync<IOException>(() => audition.RestoreAsync());
        Assert.Same(candidate, audition.Draft);
        fail = false;
        await audition.RestoreAsync();
        Assert.Null(audition.Draft);
        Assert.Equal([candidate, null], changes);
    }

    [Fact]
    public async Task DismissingAuditionUsesTheRestorationPathEvenWhenTheDeviceIsUnavailable()
    {
        var original = new ParametricEqualizer(-2, []);
        var draft = new ParametricEqualizer(-4, []);
        bool restored = false;
        var audition = new EqAudition(original, settings =>
        {
            Assert.Same(draft, settings);
            return Task.CompletedTask;
        }, settings =>
        {
            Assert.Same(original, settings);
            restored = true;
            return Task.CompletedTask;
        });

        await audition.ListenAsync(draft);
        await audition.RestoreOnCloseAsync();
        Assert.True(restored);
        Assert.Null(audition.Draft);
    }
}
