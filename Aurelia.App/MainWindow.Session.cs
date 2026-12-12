using System.Diagnostics;
using Aurelia.Audio;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Aurelia.App;

public sealed partial class MainWindow
{
    private static string SessionStateFile => Path.Combine(DataDirectory, "session.json");
    private SessionState _sessionState = new();

    private void LoadSessionPreferences()
    {
        _sessionState = SessionStateStore.Load(SessionStateFile);
        var theme = _sessionState.Theme switch
        {
            "Light" => ElementTheme.Light,
            "Dark" => ElementTheme.Dark,
            _ => ElementTheme.Default
        };
        ApplyTheme(theme);
        SyncThemeMenuSelection(theme);
        _shufflePlayback = _sessionState.Shuffle;
        _repeatTrack = _sessionState.Repeat;
        _showRemainingTime = _sessionState.ShowRemainingTime;
        if (!string.IsNullOrWhiteSpace(_sessionState.PreferredDeviceId))
        {
            _player.SetPreferredDevice(_sessionState.PreferredDeviceId);
        }
        _replayGainMode = (ReplayGainMode)Math.Clamp(_sessionState.ReplayGainMode, 0, 2);
        SyncReplayGainSelector();
    }

    private void SyncThemeMenuSelection(ElementTheme theme)
    {
        string targetTag = theme switch
        {
            ElementTheme.Light => "Light",
            ElementTheme.Dark => "Dark",
            _ => ""
        };
        if (ThemeMenuFlyout is null) return;
        foreach (var item in ThemeMenuFlyout.Items.OfType<RadioMenuFlyoutItem>())
        {
            item.IsChecked = (item.Tag?.ToString() ?? "") == targetTag;
        }
    }

    private async Task RestoreLastPlaybackSessionAsync()
    {
        if (_closing || _busy || _player.Track is not null) return;
        string? path = _sessionState.LastLocalPath;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;

        double targetSeconds = Math.Max(0, _sessionState.PositionSeconds);
        try
        {
            await RunCommandAsync(() => Task.Run(() =>
            {
                _player.SetReplayGainLinear(ComputeReplayGainForPath(path));
                _player.Open(path);
                _localQueue = null;
                ReleaseDriveFile();
                _playingExploreSample = null;
                _openedLyricsTrack = LyricsTrack.ForLocalFile(path);
                if (targetSeconds > 0.5 && _player.Track is { } opened && targetSeconds < opened.Duration.TotalSeconds - 1)
                {
                    _player.Seek(TimeSpan.FromSeconds(targetSeconds));
                }
            }));
        }
        catch (Exception error)
        {
            Debug.WriteLine(error);
        }
    }

    private void SaveSessionState()
    {
        string theme = Shell.RequestedTheme switch
        {
            ElementTheme.Light => "Light",
            ElementTheme.Dark => "Dark",
            _ => "Default"
        };
        string? localPath = _playingDriveName is null && _playingExploreSample is null &&
            _openedLyricsTrack is { } track && File.Exists(track.AudioPath)
            ? track.AudioPath : _sessionState.LastLocalPath;
        double position = localPath is not null && _player.Track is not null
            ? Math.Max(0, Timeline.Value) : 0;

        _sessionState = new SessionState(
            Theme: theme,
            Shuffle: _shufflePlayback,
            Repeat: _repeatTrack,
            ShowRemainingTime: _showRemainingTime,
            LastLocalPath: localPath,
            PositionSeconds: position,
            PreferredDeviceId: _player.PreferredDeviceId,
            ReplayGainMode: (int)_replayGainMode);
        SessionStateStore.Save(SessionStateFile, _sessionState);
    }
}
