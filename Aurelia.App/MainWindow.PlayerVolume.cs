using System.Diagnostics;
using System.Runtime.InteropServices;
using Aurelia.Audio;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace Aurelia.App;

public sealed partial class MainWindow
{
    private bool _updatingVolume;
    private double _lastNonZeroVolume = 80;

    private void UpdatePlayerVolumeControls(bool ready)
    {
        _updatingVolume = true;
        try
        {
            bool exclusive = _player.HasPlaybackSession && _player.Track?.OutputMode == PlaybackMode.Exclusive;
            float? volume = ready ? _player.SharedVolume : null;
            PlayerVolume.IsEnabled = CompactPlayerVolume.IsEnabled = volume is not null;
            if (MiniPlayerVolume is not null) MiniPlayerVolume.IsEnabled = volume is not null;
            PlayerMuteButton.IsEnabled = volume is not null;
            if (volume is { } level)
            {
                double percent = Math.Round(level * 100);
                if (percent > 0) _lastNonZeroVolume = percent;
                PlayerVolume.Value = CompactPlayerVolume.Value = percent;
                if (MiniPlayerVolume is not null) MiniPlayerVolume.Value = percent;
                PlayerVolumeText.Text = $"{percent:0}%";
                PlayerMuteIcon.Glyph = percent <= 0 ? "\uE74F" : percent < 45 ? "\uE993" : "\uE767";
            }
            else if (exclusive)
            {
                PlayerVolumeText.Text = "DAC";
                PlayerMuteIcon.Glyph = "\uE72E";
            }
            else
            {
                PlayerVolumeText.Text = "—";
                PlayerMuteIcon.Glyph = "\uE767";
            }
            if (MiniVolumeIcon is not null) MiniVolumeIcon.Glyph = PlayerMuteIcon.Glyph;

            string hint = exclusive
                ? "Âm lượng do thiết bị điều khiển (WASAPI Exclusive)" : "Âm lượng Aurelia trong bộ trộn Windows";
            CompactPlayerVolume.Header = hint;
            AutomationProperties.SetHelpText(PlayerVolume, hint);
            ToolTipService.SetToolTip(PlayerVolume, hint);
            ToolTipService.SetToolTip(PlayerMuteButton, exclusive ? hint : "Tắt / Bật tiếng (M)");
        }
        catch (Exception error) when (error is COMException or InvalidOperationException)
        {
            PlayerVolume.IsEnabled = CompactPlayerVolume.IsEnabled = false;
            PlayerMuteButton.IsEnabled = false;
            Debug.WriteLine(error);
        }
        finally
        {
            _updatingVolume = false;
        }
        SyncTrayPopover();
    }

    private void PlayerMuteClicked(object sender, RoutedEventArgs args)
    {
        ToggleMuteVolume();
    }

    private void ToggleMuteVolume()
    {
        if (_busy || _closing || _player.Track?.OutputMode != PlaybackMode.Shared || !PlayerVolume.IsEnabled) return;
        double target = PlayerVolume.Value > 0 ? 0 : Math.Max(10, _lastNonZeroVolume);
        try
        {
            _player.SetSharedVolume((float)(target / 100));
        }
        catch (Exception error) when (error is COMException or InvalidOperationException)
        {
            Debug.WriteLine(error);
        }
        UpdatePlayerVolumeControls(PlayButton.IsEnabled);
    }

    private void PlayerVolumeChanged(object sender, RangeBaseValueChangedEventArgs args)
    {
        if (_updatingVolume || _busy || _closing || _player.Track?.OutputMode != PlaybackMode.Shared) return;
        try
        {
            _player.SetSharedVolume((float)(args.NewValue / 100));
        }
        catch (Exception error) when (error is COMException or InvalidOperationException)
        {
            Debug.WriteLine(error);
        }
        UpdatePlayerVolumeControls(PlayButton.IsEnabled);
    }
}
