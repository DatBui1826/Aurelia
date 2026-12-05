using System.Runtime.InteropServices;
using Aurelia.Audio;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.Windows.Storage.Pickers;

namespace Aurelia.App;

public sealed partial class MainWindow : Window
{
    private readonly LocalPlayer _player = new();
    private readonly DispatcherQueueTimer _displayTimer;
    private readonly DispatcherQueueTimer _seekTimer;
    private bool _busy;
    private bool _closing;
    private bool _updatingTimeline;
    private Exception? _lastPlaybackError;

    public MainWindow()
    {
        InitializeComponent();
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1040, 680));
        ApplyTheme(ElementTheme.Default);
        UpdateSignalPath(null);
        UpdateOutputModeControls(ready: true);

        _displayTimer = DispatcherQueue.CreateTimer();
        _displayTimer.Interval = TimeSpan.FromMilliseconds(150);
        _displayTimer.Tick += async (_, _) => await UpdatePlaybackDisplayAsync();
        _displayTimer.Start();

        _seekTimer = DispatcherQueue.CreateTimer();
        _seekTimer.Interval = TimeSpan.FromMilliseconds(200);
        _seekTimer.IsRepeating = false;
        _seekTimer.Tick += async (_, _) => await SeekAsync();
        StartWatchingAudioOutput();
        Closed += OnClosed;
        _ = InitializeDriveAsync();
    }

    private void ThemeClicked(object sender, RoutedEventArgs args)
    {
        var theme = ((RadioMenuFlyoutItem)sender).Tag switch
        {
            "Light" => ElementTheme.Light,
            "Dark" => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };
        ApplyTheme(theme);
    }

    private void ApplyTheme(ElementTheme theme)
    {
        Shell.RequestedTheme = theme;
        AppWindow.TitleBar.PreferredTheme = theme switch
        {
            ElementTheme.Light => TitleBarTheme.Light,
            ElementTheme.Dark => TitleBarTheme.Dark,
            _ => TitleBarTheme.UseDefaultAppMode,
        };
    }

    private void ShellSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (Shell.XamlRoot is { } root && AppWindow.Presenter is OverlappedPresenter presenter)
        {
            int minimumWidth = (int)Math.Ceiling(390 * root.RasterizationScale);
            int minimumHeight = (int)Math.Ceiling(350 * root.RasterizationScale);
            if (presenter.PreferredMinimumWidth != minimumWidth || presenter.PreferredMinimumHeight != minimumHeight)
            {
                presenter.PreferredMinimumWidth = minimumWidth;
                presenter.PreferredMinimumHeight = minimumHeight;
            }
        }

        double width = args.NewSize.Width;
        bool wide = width >= 720;
        Grid.SetColumnSpan(NavigationRail, wide ? 1 : 2);
        Grid.SetRowSpan(NavigationRail, wide ? 2 : 1);
        SectionLinks.Orientation = wide ? Orientation.Vertical : Orientation.Horizontal;
        Grid.SetColumn(SectionContent, wide ? 1 : 0);
        Grid.SetColumnSpan(SectionContent, wide ? 1 : 2);
        Grid.SetRow(SectionContent, wide ? 0 : 1);
        Grid.SetRowSpan(SectionContent, wide ? 2 : 1);

        var actions = width < 590 ? Orientation.Vertical : Orientation.Horizontal;
        DriveAccountActions.Orientation = actions;
        EqActions.Orientation = actions;

        PlayerBar.ColumnDefinitions[0].Width = wide ? new GridLength(220) : GridLength.Auto;
        PlayerBar.ColumnDefinitions[2].Width = wide ? new GridLength(220) : GridLength.Auto;
        Grid.SetColumnSpan(PlayerTrack, wide ? 1 : 2);
        Grid.SetRowSpan(PlayerTrack, wide ? 2 : 1);
        Grid.SetColumn(PlayButton, wide ? 1 : 2);
        PlayButton.HorizontalAlignment = wide ? HorizontalAlignment.Center : HorizontalAlignment.Right;
        Grid.SetColumnSpan(PlayerTimeline, wide ? 1 : 4);
        Grid.SetColumn(PlayerTimeline, wide ? 1 : 0);
        Grid.SetColumn(PlayerShortcuts, wide ? 2 : 3);
        Grid.SetRowSpan(PlayerShortcuts, wide ? 2 : 1);
        PlayerOutputMode.Visibility = wide ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowSectionClicked(object sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: FrameworkElement section } link)
        {
            if (section == NowPlayingSection && NowPlayingSection.Visibility != Visibility.Visible)
            {
                _nowEntryButton = link;
            }
            ShowSection(section, link.FocusState == FocusState.Keyboard);
        }
    }

    private void ShowSection(FrameworkElement section, bool focus = false, SelectorBarItem? nowTab = null)
    {
        bool nowPlaying = section == NowPlayingSection;
        bool openingNow = nowPlaying && NowPlayingSection.Visibility != Visibility.Visible;
        NavigationRail.Visibility = nowPlaying ? Visibility.Collapsed : Visibility.Visible;
        ShellHeader.Visibility = NavigationRail.Visibility;
        SectionContent.Visibility = NavigationRail.Visibility;
        NowPlayingSection.Visibility = nowPlaying ? Visibility.Visible : Visibility.Collapsed;
        UpdateNowDriveStatus();
        if (nowPlaying)
        {
            if (openingNow)
            {
                NowPlayingSection.UpdateLayout();
            }
            NowTabs.SelectedItem = nowTab ?? NowLyricsTab;
            UpdateNowPlayingTrack(_player.Track);
            QueueLyricsFollow();
            if (openingNow && !focus)
            {
                DismissNowPlayingButton.Focus(FocusState.Programmatic);
            }
        }
        else
        {
            _nowReturnSection = section;
            LibrarySection.Visibility = section == LibrarySection ? Visibility.Visible : Visibility.Collapsed;
            ExploreSection.Visibility = section == ExploreSection ? Visibility.Visible : Visibility.Collapsed;
            MainScroll.Visibility = section == AudioSection ? Visibility.Visible : Visibility.Collapsed;
            if (section == ExploreSection)
            {
                _ = EnsureExploreAsync();
            }
            else if (section == AudioSection)
            {
                MainScroll.UpdateLayout();
                section.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0 });
            }
        }
        if (focus && FocusManager.FindFirstFocusableElement(section) is UIElement firstControl)
        {
            firstControl.Focus(FocusState.Keyboard);
        }
    }

    private async void OpenClicked(object sender, RoutedEventArgs args)
    {
        await RunCommandAsync(async () =>
        {
            var picker = new FileOpenPicker(AppWindow.Id);
            picker.FileTypeFilter.Add(".flac");
            picker.FileTypeFilter.Add(".wav");
            var file = await picker.PickSingleFileAsync();
            if (file is null || _closing)
            {
                return;
            }

            string path = file.Path;
            _driveNoticeForPlayback = false;
            UpdateNowDriveStatus();
            await Task.Run(() => OpenLocalPlayback(path));
        });
    }

    private void OpenLocalPlayback(string path, ExploreCard? sample = null)
    {
        _player.Open(path);
        ReleaseDriveFile();
        _playingExploreSample = sample;
        _openedLyricsTrack = sample is null ? LyricsTrack.ForLocalFile(path) : null;
        _player.SetPlaying(true);
    }

    private async void PlayClicked(object sender, RoutedEventArgs args)
    {
        if (_busy || _closing)
        {
            return;
        }

        bool play = PlaybackIcon.Symbol == Symbol.Play;
        bool outputChanged = TakeOutputChange();
        TimeSpan? target = _seekTimer.IsRunning ? TimeSpan.FromSeconds(Timeline.Value) : null;
        await RunCommandAsync(() => Task.Run(() =>
        {
            if (outputChanged)
            {
                _player.SuspendOutput(target);
            }
            else if (target is { } position)
            {
                _player.Seek(position);
            }

            _player.SetPlaying(play);
        }));
    }

    private void TimelineChanged(object sender, RangeBaseValueChangedEventArgs args)
    {
        if (_updatingTimeline || _busy || _player.Track is null)
        {
            return;
        }

        Elapsed.Text = FormatTime(TimeSpan.FromSeconds(args.NewValue));
        _seekTimer.Stop();
        _seekTimer.Start();
    }

    private async Task SeekAsync()
    {
        bool restoreFocus = Timeline.FocusState == FocusState.Keyboard;
        TimeSpan target = TimeSpan.FromSeconds(Timeline.Value);
        await RunCommandAsync(() => Task.Run(() => _player.Seek(target)));
        if (restoreFocus && !_closing && Timeline.IsEnabled)
        {
            Timeline.Focus(FocusState.Keyboard);
        }
    }

    private async Task RunCommandAsync(Func<Task> command, bool propagateError = false)
    {
        if (_busy || _closing)
        {
            return;
        }

        _busy = true;
        _seekTimer.Stop();
        UpdateEnabled();
        ErrorNotice.IsOpen = false;
        _lastPlaybackError = null;
        try
        {
            await command();
        }
        catch (Exception exception) when (!propagateError)
        {
            if (!_closing)
            {
                ShowError(exception);
            }
        }
        finally
        {
            _busy = false;
            if (_closing)
            {
                await Task.Run(DisposePlayer);
            }
            else
            {
                UpdateTrack();
                UpdatePosition();
            }
        }
    }

    private void UpdateTrack()
    {
        TrackDetails? track = _player.Track;
        TrackTitle.Text = _playingExploreSample?.Title ?? _playingDriveName ?? track?.FileName ?? "Chưa chọn bài hát";
        AutomationProperties.SetName(PlayerTrack, $"Mở Đang phát · {TrackTitle.Text}");
        TrackSource.Visibility = track is null ? Visibility.Collapsed : Visibility.Visible;
        Duration.Text = FormatTime(track?.Duration ?? TimeSpan.Zero);
        FormatDetails.Visibility = track is null ? Visibility.Collapsed : Visibility.Visible;
        AudioOutputStatus.Visibility = _player.IsOutputSuspended ? Visibility.Visible : Visibility.Collapsed;
        if (track is not null)
        {
            TrackSource.Text = _playingExploreSample is { } sample ? $"{sample.Artist} · Nghe thử 30 giây" :
                $"{track.Source.Encoding} · {track.Source.BitsPerSample} bit / {track.Source.SampleRate / 1000d:0.###} kHz";
        }
        UpdateSignalPath(track);
        _eqDialog?.RefreshTrackFormat();

        _updatingTimeline = true;
        Timeline.Maximum = Math.Max(1, track?.Duration.TotalSeconds ?? 0);
        _updatingTimeline = false;
        LyricsEmpty.Text = _playingExploreSample is null ? "Mở một bài để xem lời bài hát." : "Bản nghe thử này không có lời.";
        RefreshLyricsTrack(track is null ? null : _openedLyricsTrack);
        UpdateNowPlayingTrack(track);
        UpdateEnabled();
    }

    private PlaybackSnapshot? UpdatePosition()
    {
        if (_busy || _closing || _seekTimer.IsRunning)
        {
            return null;
        }

        try
        {
            PlaybackSnapshot snapshot = _player.GetSnapshot();
            if (LocalPlayer.IsOutputLost(snapshot.Error))
            {
                _ = SuspendPlaybackForOutputChangeAsync();
                return null;
            }

            Symbol symbol = snapshot.IsPlaying ? Symbol.Pause : Symbol.Play;
            if (PlaybackIcon.Symbol != symbol)
            {
                PlaybackIcon.Symbol = symbol;
                string action = snapshot.IsPlaying ? "Tạm dừng" : "Phát";
                AutomationProperties.SetName(PlayButton, action);
                ToolTipService.SetToolTip(PlayButton, action);
            }
            Elapsed.Text = FormatTime(snapshot.Position);
            _updatingTimeline = true;
            Timeline.Value = snapshot.Position.TotalSeconds;
            _updatingTimeline = false;
            UpdateLyricsPosition(snapshot.Position);
            UpdateNowQueue();
            if (snapshot.Error is not null && snapshot.Error != _lastPlaybackError)
            {
                _lastPlaybackError = snapshot.Error;
                ShowError(snapshot.Error);
            }

            return snapshot;
        }
        catch (Exception exception)
        {
            if (_lastPlaybackError is null)
            {
                _lastPlaybackError = exception;
                ShowError(exception);
            }

            return null;
        }
    }

    private void UpdateEnabled()
    {
        bool ready = !_busy && _driveCancellation is null;
        OpenButton.IsEnabled = ready || (!_busy && _refreshingFoldersOnStartup);
        NowOpenButton.IsEnabled = OpenButton.IsEnabled;
        UpdateOutputModeControls(ready);
        PlayButton.IsEnabled = !_busy && (_driveCancellation is null || _driveAllowsPlaybackControls) && _player.Track is not null;
        Timeline.IsEnabled = PlayButton.IsEnabled;
        EqConfigureButton.IsEnabled = ready;
        EqToggleButton.IsEnabled = ready && _eqSelection.Current.Settings is not null;
        EqToggleButton.Content = _eqSelection.Current.Enabled ? "Tắt PEQ" : "Bật PEQ";
        EqUndoButton.IsEnabled = ready && _eqSelection.Previous is not null;
        UpdateDriveControls();
        UpdateLyricsControls();
    }

    private void ShowError(Exception exception)
    {
        ErrorNotice.Message = exception switch
        {
            COMException when _player.IsOutputSuspended =>
                $"Chưa mở được đầu ra âm thanh. Chọn thiết bị trong Windows rồi bấm Phát lại. (0x{exception.HResult:X8})",
            InvalidDataException or EndOfStreamException =>
                "File thiếu dữ liệu hoặc sai định dạng. Hãy thử một file FLAC hoặc WAV khác.",
            _ => $"Hãy kiểm tra file và thiết bị âm thanh rồi thử lại. ({exception.GetType().Name}, 0x{exception.HResult:X8})"
        };
        ErrorNotice.IsOpen = true;
        _eqDialog?.ReportPlaybackError(ErrorNotice.Message);
    }

    private async void OnClosed(object sender, WindowEventArgs args)
    {
        _closing = true;
        _driveCancellation?.Cancel();
        _lyricsLookupCancellation?.Cancel();
        _openedLyricsTrack?.Prefetch?.Dispose();
        _displayTimer.Stop();
        _seekTimer.Stop();
        _outputDevices?.Dispose();
        if (!_busy)
        {
            await Task.Run(DisposePlayer);
        }
    }

    private static string FormatTime(TimeSpan position)
        => position.TotalHours >= 1 ? position.ToString(@"h\:mm\:ss") : position.ToString(@"m\:ss");
}
