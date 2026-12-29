using System.Runtime.InteropServices;
using Aurelia.Audio;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.Storage.Pickers;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace Aurelia.App;

public sealed partial class MainWindow : Window
{
    private readonly LocalPlayer _player = new();
    private readonly DispatcherQueueTimer _displayTimer;
    private readonly DispatcherQueueTimer _seekTimer;
    private bool _busy;
    private bool _closing;
    private bool _updatingTimeline;
    private TimeSpan? _pendingSeekTarget;
    private bool _showRemainingTime;
    private DateTimeOffset? _sleepDeadline;
    private bool _sleepAtTrackEnd;
    private Exception? _lastPlaybackError;
    private bool _sidebarCollapsed;
    private bool _userHidRightQueue;
    private bool _showNowPlayingQueue;
    private bool _inMiniPlayer;
    private bool _miniAlwaysOnTop = true;
    private Windows.Graphics.SizeInt32 _savedWindowSize = new(1240, 760);
    private string? _launchAudioPath;

    public MainWindow(string? launchAudioPath = null)
    {
        _launchAudioPath = launchAudioPath;
        InitializeComponent();
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1240, 760));
        ConfigureGlassBackdrop();
        ConfigureTitleBar();
        InitializeSmtc();
        InitializeTray();
        LoadSessionPreferences();
        RefreshAudioDeviceList();
        UpdateActiveNavSection(LibrarySection);
        UpdateLibraryViewPillStyles();
        UpdateSignalPath(null);
        UpdateAudioEqPreview();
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
        Shell.Loaded += RestoreLocalFolder;
        _ = InitializeDriveAsync();
        _ = LoadFavoritesAsync();
        _ = PreloadSidebarPlaylistsAsync();
    }

    private void ConfigureTitleBar()
    {
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(ShellHeader);
        AppWindow.TitleBar.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
        AppWindow.TitleBar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
        string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Aurelia.ico");
        if (File.Exists(iconPath))
        {
            AppWindow.SetIcon(iconPath);
        }
    }

    private void ConfigureGlassBackdrop()
    {
        if (DesktopAcrylicController.IsSupported())
        {
            SystemBackdrop = new DesktopAcrylicBackdrop();
        }
        else if (MicaController.IsSupported())
        {
            SystemBackdrop = new MicaBackdrop();
        }
    }

    private Brush GetThemeBrush(string key)
    {
        string themeKey = Shell.ActualTheme == ElementTheme.Light ? "Light" : "Dark";
        if (Application.Current.Resources.ThemeDictionaries.TryGetValue(themeKey, out object? dictObj) &&
            dictObj is ResourceDictionary dict && dict.TryGetValue(key, out object? value) && value is Brush themed)
        {
            return themed;
        }
        return (Brush)Application.Current.Resources[key];
    }

    private void UpdateActiveNavSection(FrameworkElement activeSection)
    {
        if (SectionLinks is null) return;
        bool favActive = ReferenceEquals(activeSection, LibrarySection) && LibraryTabs?.SelectedItem == LibraryFavorites;
        foreach (Button link in SectionLinks.Children.OfType<Button>())
        {
            bool active = ReferenceEquals(link, NavFavoritesButton)
                ? favActive
                : ReferenceEquals(link, NavLibraryButton)
                    ? ReferenceEquals(activeSection, LibrarySection) && !favActive
                    : ReferenceEquals(link.Tag, activeSection);
            if (active)
            {
                link.Background = GetThemeBrush("AureliaNavActiveBrush");
                link.BorderBrush = GetThemeBrush("AureliaAccentBrush");
                link.BorderThickness = new Thickness(3, 0, 0, 0);
            }
            else
            {
                link.ClearValue(Control.BackgroundProperty);
                link.ClearValue(Control.BorderBrushProperty);
                link.BorderThickness = new Thickness(0);
            }
        }
    }

    private void ToggleSidebarCollapsedClicked(object sender, RoutedEventArgs args)
    {
        _sidebarCollapsed = !_sidebarCollapsed;
        UpdateResponsiveChrome(Shell.ActualWidth);
    }

    private void ToggleRightQueuePaneClicked(object sender, RoutedEventArgs args)
    {
        if (NowPlayingSection.Visibility == Visibility.Visible)
        {
            _showNowPlayingQueue = !_showNowPlayingQueue;
            if (NowTabs.SelectedItem == NowQueueTab)
            {
                NowTabs.SelectedItem = NowLyricsTab;
            }
            UpdateRightQueueVisibility();
            return;
        }
        if (SideLyrics.Visibility == Visibility.Visible)
        {
            _showSideLyrics = false;
            _userHidRightQueue = false;
            UpdateLyricsPlacement();
            return;
        }
        _userHidRightQueue = RightQueuePane.Visibility == Visibility.Visible;
        UpdateRightQueueVisibility();
    }

    private void CloseRightQueuePaneClicked(object sender, RoutedEventArgs args)
    {
        if (NowPlayingSection.Visibility == Visibility.Visible)
        {
            _showNowPlayingQueue = false;
        }
        else
        {
            _userHidRightQueue = true;
        }
        UpdateRightQueueVisibility();
    }

    private void NavFavoritesClicked(object sender, RoutedEventArgs args)
    {
        ShowSection(LibrarySection);
        LibraryTabs.SelectedItem = LibraryFavorites;
        UpdateActiveNavSection(LibrarySection);
    }

    private void UpdateRightQueueVisibility()
    {
        if (RightQueuePane is null || Shell is null) return;
        bool nowPlaying = NowPlayingSection.Visibility == Visibility.Visible;
        bool canShow = nowPlaying
            ? _showNowPlayingQueue && Shell.ActualWidth >= 780
            : SideLyrics.Visibility != Visibility.Visible && !_userHidRightQueue && Shell.ActualWidth >= 1060;

        RightQueuePane.Width = nowPlaying ? 248 : 284;
        if (RightQueueHeader is not null)
        {
            RightQueueHeader.Padding = nowPlaying
                ? new Thickness(14, 42, 10, 10)
                : new Thickness(14, 12, 10, 12);
        }
        RightQueuePane.Visibility = canShow ? Visibility.Visible : Visibility.Collapsed;
        Grid.SetColumnSpan(NowPlayingSection, nowPlaying && canShow ? 2 : 3);
        var activeBg = canShow ? GetThemeBrush("AureliaNavActiveBrush") : null;
        if (ToggleQueuePaneButton is not null) ToggleQueuePaneButton.Background = activeBg;
        if (PlayerQueueButton is not null) PlayerQueueButton.Background = activeBg;
        if (canShow) UpdateNowQueue();
    }

    private void ToggleMiniPlayerClicked(object sender, RoutedEventArgs args)
    {
        if (_inMiniPlayer)
        {
            _inMiniPlayer = false;
            AppWindow.SetPresenter(AppWindowPresenterKind.Overlapped);
            if (AppWindow.Presenter is OverlappedPresenter overlapped)
            {
                overlapped.IsAlwaysOnTop = false;
                overlapped.IsMaximizable = true;
                overlapped.IsMinimizable = true;
            }
            AppWindow.Resize(_savedWindowSize);
            MiniPlayerOverlay.Visibility = Visibility.Collapsed;
            MainWorkspaceGrid.Visibility = Visibility.Visible;
            PlayerBarContainer.Visibility = Visibility.Visible;
            bool nowPlaying = NowPlayingSection.Visibility == Visibility.Visible;
            ShellHeader.Visibility = nowPlaying ? Visibility.Collapsed : Visibility.Visible;
            SetTitleBar(nowPlaying ? NowPlayingTopBar : ShellHeader);
            MiniPlayerIcon.Glyph = "\uEE49";
            ToolTipService.SetToolTip(MiniPlayerButton, "Mini Player luôn nổi trên cùng");
            UpdateResponsiveChrome(Shell.ActualWidth);
        }
        else
        {
            _savedWindowSize = AppWindow.Size;
            _inMiniPlayer = true;
            _miniAlwaysOnTop = true;
            ShellHeader.Visibility = Visibility.Collapsed;
            MainWorkspaceGrid.Visibility = Visibility.Collapsed;
            PlayerBarContainer.Visibility = Visibility.Collapsed;
            MiniPlayerOverlay.Visibility = Visibility.Visible;
            ApplyMiniPlayerPresenter();
            SetTitleBar(MiniPlayerTitleBar);
            MiniPlayerIcon.Glyph = "\uE740";
            ToolTipService.SetToolTip(MiniPlayerButton, "Quay lại cửa sổ chính");
        }
    }

    private void ToggleMiniPinClicked(object sender, RoutedEventArgs args)
    {
        if (!_inMiniPlayer) return;
        _miniAlwaysOnTop = !_miniAlwaysOnTop;
        ApplyMiniPlayerPresenter();
    }

    private void ApplyMiniPlayerPresenter()
    {
        var miniSize = new Windows.Graphics.SizeInt32(436, 198);
        if (_miniAlwaysOnTop)
        {
            AppWindow.SetPresenter(AppWindowPresenterKind.CompactOverlay);
            MiniPlayerTitleBar.Padding = new Thickness(0, 0, 44, 0);
            MiniPinIcon.Glyph = "\uE840";
            MiniPinIcon.Foreground = GetThemeBrush("AureliaAccentBrush");
            ToolTipService.SetToolTip(MiniPinButton, "Đang ghim luôn nổi trên cùng (bấm để bỏ ghim)");
        }
        else
        {
            AppWindow.SetPresenter(AppWindowPresenterKind.Overlapped);
            if (AppWindow.Presenter is OverlappedPresenter overlapped)
            {
                overlapped.IsAlwaysOnTop = false;
                overlapped.IsMaximizable = false;
                overlapped.IsMinimizable = true;
            }
            MiniPlayerTitleBar.Padding = new Thickness(0, 0, 138, 0);
            MiniPinIcon.Glyph = "\uE77A";
            MiniPinIcon.Foreground = GetThemeBrush("AureliaMutedBrush");
            ToolTipService.SetToolTip(MiniPinButton, "Ghim luôn nổi trên cùng");
        }
        AppWindow.Resize(miniSize);
    }

    private void SleepTimerSelected(object sender, RoutedEventArgs args)
    {
        if (sender is not MenuFlyoutItem { Tag: string tag }) return;
        if (tag == "track")
        {
            _sleepDeadline = null;
            _sleepAtTrackEnd = true;
        }
        else if (int.TryParse(tag, out int minutes) && minutes > 0)
        {
            _sleepAtTrackEnd = false;
            _sleepDeadline = DateTimeOffset.UtcNow.AddMinutes(minutes);
        }
        else
        {
            _sleepAtTrackEnd = false;
            _sleepDeadline = null;
        }
        UpdateSleepTimerDisplay();
    }

    private void UpdateSleepTimerDisplay()
    {
        if (_sleepAtTrackEnd)
        {
            SleepTimerLabel.Text = "Hết bài";
            SleepTimerLabel.Visibility = Visibility.Visible;
            return;
        }
        if (_sleepDeadline is { } deadline)
        {
            var remaining = deadline - DateTimeOffset.UtcNow;
            if (remaining <= TimeSpan.Zero)
            {
                _sleepDeadline = null;
                SleepTimerLabel.Text = "";
                SleepTimerLabel.Visibility = Visibility.Collapsed;
                if (PlayButton.IsEnabled && PlaybackIcon.Symbol == Symbol.Pause)
                {
                    PlayClicked(PlayButton, new RoutedEventArgs());
                }
                return;
            }
            SleepTimerLabel.Text = FormatTime(remaining);
            SleepTimerLabel.Visibility = Visibility.Visible;
        }
        else
        {
            SleepTimerLabel.Text = "";
            SleepTimerLabel.Visibility = Visibility.Collapsed;
        }
    }

    private void ToggleRemainingTimeClicked(object sender, RoutedEventArgs args)
    {
        _showRemainingTime = !_showRemainingTime;
        UpdateDurationText(_player.Track?.Duration ?? TimeSpan.Zero, TimeSpan.FromSeconds(Timeline.Value));
    }

    private void UpdateDurationText(TimeSpan total, TimeSpan position)
    {
        if (_showRemainingTime && total > TimeSpan.Zero)
        {
            var remaining = total > position ? total - position : TimeSpan.Zero;
            Duration.Text = "-" + FormatTime(remaining);
        }
        else
        {
            Duration.Text = FormatTime(total);
        }
    }

    private void ShellPreviewKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (_closing || _busy) return;
        var focused = Shell.XamlRoot is { } root ? FocusManager.GetFocusedElement(root) : null;
        if (focused is TextBox or PasswordBox or RichEditBox or AutoSuggestBox or ComboBox) return;

        switch (args.Key)
        {
            case Windows.System.VirtualKey.Space when PlayButton.IsEnabled:
                args.Handled = true;
                PlayClicked(PlayButton, new RoutedEventArgs());
                break;
            case Windows.System.VirtualKey.M:
                args.Handled = true;
                ToggleMuteVolume();
                break;
            case Windows.System.VirtualKey.L:
                args.Handled = true;
                if (NowPlayingSection.Visibility == Visibility.Visible) DismissNowPlaying();
                else ShowSection(NowPlayingSection, nowTab: NowLyricsTab);
                break;
            case Windows.System.VirtualKey.F when PlayerFavorite.IsEnabled:
                args.Handled = true;
                FavoriteClicked(PlayerFavorite, new RoutedEventArgs());
                break;
            case (Windows.System.VirtualKey)191: // '/'
                args.Handled = true;
                FocusLibrarySearch();
                break;
            case Windows.System.VirtualKey.Left when PlayButton.IsEnabled:
                args.Handled = true;
                if (IsControlPressed())
                {
                    if (PlayerPrevious.IsEnabled) PreviousTrackClicked(PlayerPrevious, new RoutedEventArgs());
                }
                else
                {
                    NudgeTimelineBy(-5);
                }
                break;
            case Windows.System.VirtualKey.Right when PlayButton.IsEnabled:
                args.Handled = true;
                if (IsControlPressed())
                {
                    if (PlayerNext.IsEnabled) NextTrackClicked(PlayerNext, new RoutedEventArgs());
                }
                else
                {
                    NudgeTimelineBy(5);
                }
                break;
            case Windows.System.VirtualKey.Up when PlayerVolume.IsEnabled:
                args.Handled = true;
                PlayerVolume.Value = Math.Min(100, PlayerVolume.Value + 5);
                break;
            case Windows.System.VirtualKey.Down when PlayerVolume.IsEnabled:
                args.Handled = true;
                PlayerVolume.Value = Math.Max(0, PlayerVolume.Value - 5);
                break;
        }
    }

    private static bool IsControlPressed() =>
        (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control) &
            Windows.UI.Core.CoreVirtualKeyStates.Down) != 0;

    private void NudgeTimelineBy(double deltaSeconds)
    {
        if (_player.Track is not { } track) return;
        double next = Math.Clamp(Timeline.Value + deltaSeconds, 0, track.Duration.TotalSeconds);
        Timeline.Value = next;
    }

    private void ShellDragOver(object sender, DragEventArgs args)
    {
        if (args.DataView.Contains(StandardDataFormats.StorageItems))
        {
            args.AcceptedOperation = DataPackageOperation.Copy;
            args.DragUIOverride.Caption = "Phát nhạc hoặc mở thư mục trong Aurelia";
            args.DragUIOverride.IsCaptionVisible = true;
        }
    }

    private async void ShellDrop(object sender, DragEventArgs args)
    {
        if (_busy || _closing || !args.DataView.Contains(StandardDataFormats.StorageItems)) return;
        var items = await args.DataView.GetStorageItemsAsync();
        if (items.Count == 0 || _closing) return;

        if (items[0] is StorageFolder folder)
        {
            ShowSection(LibrarySection);
            LibraryTabs.SelectedItem = LibraryAlbums;
            var tracks = await Task.Run(() =>
            {
                var found = LocalMusicFolder.Read(folder.Path);
                LocalMusicFolder.RememberChoice(LocalFolderChoiceFile, folder.Path);
                return EnrichLocalTrackTags(found, CancellationToken.None);
            });
            if (!_closing) SetLocalFolder(folder.Path, tracks);
            return;
        }

        var audioFile = items.OfType<StorageFile>().FirstOrDefault(f =>
            LocalPlayer.IsSupportedExtension(Path.GetExtension(f.Path)));
        if (audioFile is not null)
        {
            string path = audioFile.Path;
            _driveNoticeForPlayback = false;
            UpdateNowDriveStatus();
            await RunCommandAsync(() => Task.Run(() => OpenLocalPlayback(path)));
        }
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
        SaveSessionState();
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
        UpdateActiveNavSection(_nowReturnSection ?? LibrarySection);
    }

    private void ShellSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (Shell.XamlRoot is { } root && AppWindow.Presenter is OverlappedPresenter presenter)
        {
            int minimumWidth = (int)Math.Ceiling(360 * root.RasterizationScale);
            int minimumHeight = (int)Math.Ceiling(350 * root.RasterizationScale);
            if (presenter.PreferredMinimumWidth != minimumWidth || presenter.PreferredMinimumHeight != minimumHeight)
            {
                presenter.PreferredMinimumWidth = minimumWidth;
                presenter.PreferredMinimumHeight = minimumHeight;
            }
        }

        UpdateResponsiveChrome(args.NewSize.Width);
    }

    private void UpdateResponsiveChrome(double width)
    {
        if (width <= 0 || ShellHeader is null || _inMiniPlayer) return;
        bool wide = width >= 720;
        bool compact = width <= 470;
        bool stackedPlayer = !wide && !compact;
        bool railCollapsed = wide && (_sidebarCollapsed || width < 900);

        ShellHeader.ColumnSpacing = compact ? 5 : 10;
        ShellHeader.Padding = compact ? new Thickness(10, 8, 146, 8) : new Thickness(14, 8, 152, 8);
        BrandTitle.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        SubfolderPillsBorder.Visibility = SubfolderPillsPanel.Children.Count > 1 && width >= 860
            ? Visibility.Visible : Visibility.Collapsed;

        NavigationRail.Width = wide ? (railCollapsed ? 64 : 232) : double.NaN;
        Grid.SetColumnSpan(NavigationRail, wide ? 1 : 3);
        Grid.SetRowSpan(NavigationRail, wide ? 2 : 1);
        SectionLinks.Orientation = wide ? Orientation.Vertical : Orientation.Horizontal;
        SectionLinks.Spacing = compact ? 2 : 3;
        SectionLinks.Padding = railCollapsed ? new Thickness(8, 10, 8, 8)
            : width < 520 ? new Thickness(4, 6, 4, 6) : new Thickness(10, 10, 10, 8);
        Visibility navLabelVis = railCollapsed ? Visibility.Collapsed : Visibility.Visible;
        NavLibraryLabel.Visibility = navLabelVis;
        NavFavoritesLabel.Visibility = navLabelVis;
        if (NavFavoritesGrid is not null)
        {
            NavFavoritesGrid.ColumnSpacing = railCollapsed ? 0 : 11;
            NavFavoritesGrid.HorizontalAlignment = railCollapsed ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
            NavFavoritesGrid.ColumnDefinitions[1].Width = railCollapsed ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        }
        NavPlaylistLabel.Visibility = navLabelVis;
        NavAudioLabel.Visibility = navLabelVis;
        NavNowPlayingLabel.Visibility = navLabelVis;
        SidebarFavBadge.Visibility = !railCollapsed && (_favorites?.Count ?? 0) > 0 ? Visibility.Visible : Visibility.Collapsed;
        SidebarPlaylistsSection.Visibility = wide && !railCollapsed ? Visibility.Visible : Visibility.Collapsed;
        SidebarOutputCard.Visibility = wide && !railCollapsed ? Visibility.Visible : Visibility.Collapsed;

        foreach (Button link in SectionLinks.Children.OfType<Button>())
        {
            link.HorizontalContentAlignment = railCollapsed ? HorizontalAlignment.Center : HorizontalAlignment.Left;
            link.Padding = railCollapsed ? new Thickness(0, 8, 0, 8)
                : compact ? new Thickness(4, 4, 4, 4)
                : width < 520 ? new Thickness(6, 4, 6, 4) : new Thickness(12, 5, 12, 5);
        }

        Grid.SetColumn(SectionContent, wide ? 1 : 0);
        Grid.SetColumnSpan(SectionContent, wide ? 1 : 3);
        Grid.SetRow(SectionContent, wide ? 0 : 1);
        Grid.SetRowSpan(SectionContent, wide ? 2 : 1);

        var actions = width < 590 ? Orientation.Vertical : Orientation.Horizontal;
        DriveAccountActions.Orientation = actions;
        EqActions.Orientation = actions;

        PlayerBar.ColumnDefinitions[0].Width = wide ? new GridLength(220) : GridLength.Auto;
        PlayerBar.ColumnDefinitions[2].Width = GridLength.Auto;
        Grid.SetColumnSpan(PlayerTrack, wide ? 1 : 2);
        Grid.SetRowSpan(PlayerTrack, wide ? 2 : 1);
        PlayerTrack.Padding = wide ? new Thickness(0, 0, 39, 0) : new Thickness(0);
        PlayerFavorite.Visibility = wide ? Visibility.Visible : Visibility.Collapsed;
        Grid.SetRowSpan(PlayerFavorite, wide ? 2 : 1);
        Grid.SetColumn(PlayerTransport, wide ? 1 : compact ? 2 : 0);
        Grid.SetColumnSpan(PlayerTransport, stackedPlayer ? 4 : 1);
        Grid.SetRow(PlayerTransport, stackedPlayer ? 1 : 0);
        PlayerShuffle.Visibility = PlayerPrevious.Visibility = PlayerNext.Visibility = PlayerRepeat.Visibility =
            compact ? Visibility.Collapsed : Visibility.Visible;
        Grid.SetColumnSpan(PlayerTimeline, wide ? 1 : 4);
        Grid.SetColumn(PlayerTimeline, wide ? 1 : 0);
        Grid.SetRow(PlayerTimeline, stackedPlayer ? 2 : 1);
        Grid.SetColumn(PlayerShortcuts, wide ? 2 : 3);
        Grid.SetRowSpan(PlayerShortcuts, wide ? 2 : 1);
        PlayerOutputMode.Visibility = width > 900 ? Visibility.Visible : Visibility.Collapsed;
        PlayerShortcuts.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        CompactPlayerMore.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        if (!compact) CompactPlayerFlyout.Hide();
        UpdatePlayerFormatDisplay(width);
        UpdateLyricsPlacement();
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
        SetTitleBar(nowPlaying ? NowPlayingTopBar : ShellHeader);
        SetVisualizerActive(nowPlaying);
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
            UpdateActiveNavSection(section);
            LibrarySection.Visibility = section == LibrarySection ? Visibility.Visible : Visibility.Collapsed;
            PlaylistSection.Visibility = section == PlaylistSection ? Visibility.Visible : Visibility.Collapsed;
            MainScroll.Visibility = section == AudioSection ? Visibility.Visible : Visibility.Collapsed;
            if (section == PlaylistSection)
            {
                _ = OpenPlaylistsAsync();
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
        UpdateLyricsPlacement();
    }

    private async void OpenClicked(object sender, RoutedEventArgs args)
    {
        await RunCommandAsync(async () =>
        {
            var picker = new FileOpenPicker(AppWindow.Id);
            foreach (string ext in LocalPlayer.SupportedExtensions)
            {
                picker.FileTypeFilter.Add(ext);
            }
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

    private void OpenLocalPlayback(string path, string? automaticOutput = null)
    {
        bool outputSuspended = _player.IsOutputSuspended;
        _preloadedNextPath = null;
        _player.SetReplayGainLinear(ComputeReplayGainForPath(path));
        _player.Open(path);
        _localQueue = null;
        ReleaseDriveFile();
        _openedLyricsTrack = LyricsTrack.ForLocalFile(path);
        StartOpenedPlayback(automaticOutput, outputSuspended);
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
        if (_updatingTimeline || _player.Track is null)
        {
            return;
        }

        TimeSpan target = TimeSpan.FromSeconds(args.NewValue);
        Elapsed.Text = FormatTime(target);
        if (_showRemainingTime)
        {
            UpdateDurationText(_player.Track.Duration, target);
        }
        if (_busy)
        {
            _pendingSeekTarget = target;
            return;
        }

        _pendingSeekTarget = null;
        _seekTimer.Stop();
        _seekTimer.Start();
    }

    private async Task SeekAsync()
    {
        if (_busy || _closing || _player.Track is null)
        {
            return;
        }

        bool restoreFocus = Timeline.FocusState == FocusState.Keyboard;
        TimeSpan target = _pendingSeekTarget ?? TimeSpan.FromSeconds(Timeline.Value);
        _pendingSeekTarget = null;
        await RunCommandAsync(() => Task.Run(() => _player.Seek(target)));
        if (restoreFocus && !_closing && Timeline.IsEnabled)
        {
            Timeline.Focus(FocusState.Keyboard);
        }
        if (_pendingSeekTarget is not null && !_closing && !_busy)
        {
            _seekTimer.Stop();
            _seekTimer.Start();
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
        TrackTitle.Text = _playingDriveName ?? track?.FileName ?? "Chưa chọn bài hát";
        AutomationProperties.SetName(PlayerTrack, $"Mở Đang phát · {TrackTitle.Text}");
        UpdateDurationText(track?.Duration ?? TimeSpan.Zero, TimeSpan.Zero);
        FormatDetails.Visibility = track is null ? Visibility.Collapsed : Visibility.Visible;
        AudioOutputStatus.Visibility = _player.IsOutputSuspended ? Visibility.Visible : Visibility.Collapsed;
        if (track is not null)
        {
            TrackSource.Text = $"{track.Source.Encoding} · {track.Source.BitsPerSample} bit / {track.Source.SampleRate / 1000d:0.###} kHz";
            PlayerSourceMode.Text = $"{track.Source.Encoding} {track.Source.BitsPerSample}/{track.Source.SampleRate / 1000d:0.###}";
            bool isHiRes = TrackFormat.IsHighResolution(track.Source.BitsPerSample, track.Source.SampleRate);
            bool isCdLossless = !isHiRes && track.Source.QualityBadge == "CD Quality";
            PlayerHiResIcon.Visibility = isHiRes ? Visibility.Visible : Visibility.Collapsed;
            PlayerCdIcon.Visibility = isCdLossless ? Visibility.Visible : Visibility.Collapsed;
            PlayerLossyIcon.Visibility = !isHiRes && !isCdLossless ? Visibility.Visible : Visibility.Collapsed;
            string tier = isHiRes ? "Hi-Res Audio" : isCdLossless ? "CD Lossless" : track.Source.Encoding;
            ToolTipService.SetToolTip(PlayerSourceSignal, $"{tier} · {TrackSource.Text} — Bấm để xem chi tiết & FFT");
        }
        UpdatePlayerFormatDisplay(Shell.ActualWidth);
        UpdateSignalPath(track);
        _eqDialog?.RefreshTrackFormat();

        _updatingTimeline = true;
        Timeline.Maximum = Math.Max(1, track?.Duration.TotalSeconds ?? 0);
        _updatingTimeline = false;
        LyricsEmpty.Text = "Mở một bài để xem lời bài hát.";
        RefreshLyricsTrack(track is null ? null : _openedLyricsTrack);
        SyncActiveLocalSongRow(_openedLyricsTrack?.AudioPath);
        if (_openedLyricsTrack is { } activeLocal && LocalFolderFiles.ItemsSource is LocalSongRow[] visibleRows)
        {
            var match = visibleRows.FirstOrDefault(r => string.Equals(r.Path, activeLocal.AudioPath, StringComparison.OrdinalIgnoreCase));
            if (match is not null) LocalFolderFiles.SelectedItem = match;
        }
        UpdateFavoriteButton();
        UpdateReplayGainStatus();
        UpdateNowPlayingTrack(track);
        UpdateSmtcState(PlaybackIcon.Symbol == Symbol.Pause, track is not null);
        if (track is not null) _ = UpdateSmtcMetadataAsync(TrackTitle.Text, null, null, null);
        UpdateEnabled();
        SyncTrayPopover();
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
            if (_showRemainingTime && _player.Track is { } activeTrack)
            {
                UpdateDurationText(activeTrack.Duration, snapshot.Position);
            }
            _updatingTimeline = true;
            Timeline.Value = snapshot.Position.TotalSeconds;
            _updatingTimeline = false;
            UpdateLyricsPosition(snapshot.Position, snapshot.IsPlaying);
            UpdateNowQueue();
            UpdateSmtcState(snapshot.IsPlaying, _player.Track is not null);
            SyncTrayPopover();
            if (_sleepDeadline is not null) UpdateSleepTimerDisplay();
            if (snapshot.Error is not null && snapshot.Error != _lastPlaybackError)
            {
                _lastPlaybackError = snapshot.Error;
                if (_player.Track?.OutputMode == PlaybackMode.Exclusive)
                {
                    _ = RecoverExclusiveRuntimeErrorAsync(snapshot.Error);
                }
                else
                {
                    ShowError(snapshot.Error);
                }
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
        LocalFolderFiles.IsItemClickEnabled = ready;
        UpdateOutputModeControls(ready);
        PlayButton.IsEnabled = !_busy && (_driveCancellation is null || _driveAllowsPlaybackControls) && _player.Track is not null;
        Timeline.IsEnabled = PlayButton.IsEnabled;
        UpdatePlayerTransport();
        UpdatePlayerVolumeControls(PlayButton.IsEnabled);
        EqConfigureButton.IsEnabled = ready;
        EqToggleButton.IsEnabled = ready && _eqSelection.Current.Settings is not null;
        EqToggleButton.Content = _eqSelection.Current.Enabled ? "Tắt PEQ" : "Bật PEQ";
        EqUndoButton.IsEnabled = ready && _eqSelection.Previous is not null;
        UpdateAudioEqPreview();
        UpdateDriveControls();
        UpdatePlaylistControls();
        UpdateLyricsControls();
    }

    private void UpdatePlayerFormatDisplay(double width)
    {
        bool sourceChip = width > 560 && _player.Track is not null;
        PlayerSourceSignal.Visibility = sourceChip ? Visibility.Visible : Visibility.Collapsed;
        TrackSource.Visibility = Visibility.Collapsed;
    }

    private void ShowError(Exception exception)
    {
        ErrorNotice.Title = "Không thể phát nhạc";
        ErrorNotice.Message = exception switch
        {
            COMException when _player.IsOutputSuspended =>
                $"Chưa mở được đầu ra âm thanh. Chọn thiết bị trong Windows rồi bấm Phát lại. (0x{exception.HResult:X8})",
            InvalidDataException or EndOfStreamException =>
                "File thiếu dữ liệu hoặc sai định dạng. Hãy thử một file FLAC hoặc WAV khác.",
            FileNotFoundException or DirectoryNotFoundException =>
                "Không tìm thấy file nhạc. Hãy kiểm tra thư mục hoặc chọn bài khác.",
            _ => $"Hãy kiểm tra file và thiết bị âm thanh rồi thử lại. ({exception.GetType().Name}, 0x{exception.HResult:X8})"
        };
        ErrorNotice.IsOpen = true;
        _eqDialog?.ReportPlaybackError(ErrorNotice.Message);
    }

    private async void OnClosed(object sender, WindowEventArgs args)
    {
        FlushListeningStats();
        SaveSessionState();
        DisposeSmtc();
        DisposeTray();
        DisposeFolderWatchers();
        _closing = true;
        _driveCancellation?.Cancel();
        _genreIndexCancellation?.Cancel();
        _lyricsLookupCancellation?.Cancel();
        _nextLyricsPrefetchCts?.Cancel();
        _localFolderScan?.Cancel();
        _openedLyricsTrack?.Prefetch?.Dispose();
        _displayTimer.Stop();
        _seekTimer.Stop();
        _visualizerTimer?.Stop();
        UpdateLyricsRenderSubscription();
        _outputDevices?.Dispose();
        if (!_busy)
        {
            await Task.Run(DisposePlayer);
        }
    }

    private static string FormatTime(TimeSpan position)
        => position.TotalHours >= 1 ? position.ToString(@"h\:mm\:ss") : position.ToString(@"m\:ss");
}
