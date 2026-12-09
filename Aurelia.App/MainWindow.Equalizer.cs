using Aurelia.Audio;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Aurelia.App;

public sealed partial class MainWindow
{
    private static readonly ParametricEqualizer DefaultEq = new(-6,
        [new(120, 0, 1), new(1000, 0, 1), new(5000, 0, 1)]);
    private readonly EqPresetStore _eqPresets = new(Path.Combine(DataDirectory, "library.db"));
    private EqSelection _eqSelection = new();
    private EqualizerDialog? _eqDialog;

    private async void ConfigureEqClicked(object sender, RoutedEventArgs args)
    {
        if (_busy || _closing || _eqDialog is not null || _driveCancellation is not null || Content.XamlRoot is not { } root)
        {
            return;
        }

        EqChoice current = _eqSelection.Current;
        bool canAudition = _player.Track?.Decoded.Channels is 1 or 2;
        var audition = canAudition ? new EqAudition(current.Active,
            settings => SetEqAudioAsync(settings, propagateError: true),
            settings => SetEqAudioAsync(settings, resetOutputOnFailure: true)) : null;
        var dialog = new EqualizerDialog(AppWindow.Id, _eqPresets, current.Settings ?? DefaultEq, current.Source,
            () => _player.Track?.Decoded.SampleRate, audition, canAudition ? ToggleEqPlaybackAsync : null,
            (settings, source) => ChangeEqAsync(_eqSelection.Apply(settings, source), audition?.Draft, propagateError: true))
        {
            XamlRoot = root,
            RequestedTheme = Shell.RequestedTheme,
        };
        _eqDialog = dialog;
        try
        {
            await dialog.ShowAsync();
        }
        finally
        {
            _eqDialog = null;
        }
    }

    private async void ToggleEqClicked(object sender, RoutedEventArgs args)
    {
        await ChangeEqAsync(_eqSelection.Toggle());
    }

    private async void UndoEqClicked(object sender, RoutedEventArgs args)
    {
        await ChangeEqAsync(_eqSelection.Undo());
    }

    private Task ChangeEqAsync(EqSelection next, ParametricEqualizer? auditioned = null, bool propagateError = false)
    {
        var active = next.Current.Active;
        if (EqChoice.SameSettings(auditioned, active))
        {
            active = auditioned;
        }
        return SetEqAudioAsync(active, () => _eqSelection = next, propagateError);
    }

    private Task ToggleEqPlaybackAsync()
    {
        EnsureEqCommandAvailable();
        return RunCommandAsync(() => Task.Run(_player.TogglePlayback), propagateError: true);
    }

    private Task SetEqAudioAsync(ParametricEqualizer? settings, Action? commit = null,
        bool propagateError = false, bool resetOutputOnFailure = false)
    {
        if (propagateError || resetOutputOnFailure)
        {
            EnsureEqCommandAvailable();
        }
        TimeSpan? pendingSeek = _seekTimer.IsRunning ? TimeSpan.FromSeconds(Timeline.Value) : null;
        return RunCommandAsync(async () =>
        {
            await Task.Run(() =>
            {
                try
                {
                    _player.SetEqualizer(settings, pendingSeek);
                }
                catch when (resetOutputOnFailure)
                {
                    _player.ResetEqualizerOutput(settings, pendingSeek);
                    throw;
                }
            });
            commit?.Invoke();
        }, propagateError);
    }

    private void UpdateAudioEqPreview()
    {
        if (AudioEqPreviewGraph is null) return;
        EqChoice current = _eqSelection.Current;
        var eq = current.Enabled ? current.Active : current.Settings;
        if (eq is null)
        {
            AudioEqPreviewGraph.ShowResponse(null, [], 0, -1);
            AudioCardEqStatus.Text = "PEQ đang tắt (Bypass) · Mở bộ chỉnh để tùy biến dải hoặc nạp AutoEq tai nghe.";
            return;
        }
        int rate = _player.Track?.Decoded.SampleRate ?? 48_000;
        var response = new ParametricEqualizer(0, eq.Bands).MeasureResponse(rate);
        AudioEqPreviewGraph.ShowResponse(response, eq.Bands, eq.PreampDb, -1);
        string sourceLabel = current.Source is { } hp ? $" · {hp.Model}" : "";
        AudioCardEqStatus.Text = current.Enabled
            ? $"PEQ đang bật · {eq.Bands.Count} dải · Preamp {eq.PreampDb:0.#} dB{sourceLabel}"
            : $"PEQ đang tạm tắt (Bypass) · Đã nạp {eq.Bands.Count} dải{sourceLabel}";
    }

    private void EnsureEqCommandAvailable()
    {
        if (_busy || _closing)
        {
            throw new InvalidOperationException("The player is busy or closing.");
        }
    }
}
