using System.Diagnostics;
using System.Runtime.InteropServices;
using Aurelia.Audio;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinRT.Interop;

namespace Aurelia.App;

public sealed partial class MainWindow
{
    private const int WmUser = 0x0400;
    private const int WmTrayCallback = WmUser + 0x101;
    private const int WmLButtonUp = 0x0202;
    private const int WmLButtonDblClk = 0x0203;
    private const int WmRButtonUp = 0x0205;
    private const int NimAdd = 0x00000000;
    private const int NimModify = 0x00000001;
    private const int NimDelete = 0x00000002;
    private const int NifMessage = 0x00000001;
    private const int NifIcon = 0x00000002;
    private const int NifTip = 0x00000004;
    private const int GwlpWndProc = -4;
    private const uint TpmReturnCmd = 0x0100;
    private const uint TpmRightButton = 0x0002;
    private const uint MfString = 0x00000000;
    private const uint MfSeparator = 0x00000800;

    private delegate IntPtr WndProcDelegate(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Win32Point { public int X; public int Y; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIconW(int dwMessage, ref NotifyIconData lpData);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CallWindowProcW(IntPtr lpPrevWndFunc, IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr LoadIconW(IntPtr hInstance, IntPtr lpIconName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadImageW(IntPtr hInst, string name, uint type, int cx, int cy, uint fuLoad);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenuW(IntPtr hMenu, uint uFlags, UIntPtr uIDNewItem, string? lpNewItem);

    [DllImport("user32.dll")]
    private static extern uint TrackPopupMenu(IntPtr hMenu, uint uFlags, int x, int y, int nReserved, IntPtr hWnd, IntPtr prcRect);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr hMenu);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out Win32Point lpPoint);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    private IntPtr _trayHwnd;
    private IntPtr _trayIconHandle;
    private IntPtr _prevWndProc;
    private WndProcDelegate? _trayWndProc;
    private DispatcherQueueTimer? _traySingleClickTimer;
    private TrayPopoverWindow? _trayPopover;
    private bool _trayIconAdded;
    private bool _minimizeToTrayOnClose = true;
    private bool _forceExit;
    private string _lastTrayTooltip = "";

    private void InitializeTray()
    {
        try
        {
            _trayHwnd = WindowNative.GetWindowHandle(this);
            if (_trayHwnd == IntPtr.Zero) return;
            _trayWndProc = TrayWndProc;
            _prevWndProc = SetWindowLongPtr(_trayHwnd, GwlpWndProc, Marshal.GetFunctionPointerForDelegate(_trayWndProc));
            _traySingleClickTimer = DispatcherQueue.CreateTimer();
            _traySingleClickTimer.Interval = TimeSpan.FromMilliseconds(220);
            _traySingleClickTimer.IsRepeating = false;
            _traySingleClickTimer.Tick += (_, _) => ToggleTrayPopover();
            AppWindow.Closing += OnAppWindowClosing;
        }
        catch (Exception error)
        {
            Debug.WriteLine($"Tray init skipped: {error.Message}");
        }
    }

    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_minimizeToTrayOnClose && !_forceExit)
        {
            args.Cancel = true;
            EnsureTrayIcon();
            UpdateTrayTooltip();
            AppWindow.Hide();
        }
    }

    private void MinimizeToTrayToggled(object sender, RoutedEventArgs args)
    {
        if (sender is ToggleMenuFlyoutItem toggle)
        {
            _minimizeToTrayOnClose = toggle.IsChecked;
            if (_minimizeToTrayOnClose) EnsureTrayIcon();
            else
            {
                _trayPopover?.HidePopover();
                RemoveTrayIcon();
            }
            SaveSessionState();
        }
    }

    private void EnsureTrayIcon()
    {
        if (_trayIconAdded || _trayHwnd == IntPtr.Zero) return;
        IntPtr icon = IntPtr.Zero;
        string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Aurelia.ico");
        if (File.Exists(iconPath))
        {
            const uint ImageIcon = 1;
            const uint LrLoadFromFile = 0x0010;
            icon = LoadImageW(IntPtr.Zero, iconPath, ImageIcon, 32, 32, LrLoadFromFile);
            _trayIconHandle = icon;
        }
        if (icon == IntPtr.Zero)
        {
            icon = LoadIconW(IntPtr.Zero, (IntPtr)32512); // IDI_APPLICATION
        }
        string tip = BuildTrayTooltip();
        var data = new NotifyIconData
        {
            cbSize = (uint)Marshal.SizeOf<NotifyIconData>(),
            hWnd = _trayHwnd,
            uID = 1,
            uFlags = NifMessage | NifIcon | NifTip,
            uCallbackMessage = WmTrayCallback,
            hIcon = icon,
            szTip = tip
        };
        _trayIconAdded = Shell_NotifyIconW(NimAdd, ref data);
        if (_trayIconAdded) _lastTrayTooltip = tip;
    }

    private string BuildTrayTooltip()
    {
        if (_player.Track is null) return "Aurelia — Lossless Music Player";
        string state = PlaybackIcon.Symbol == Symbol.Pause ? "Đang phát" : "Tạm dừng";
        string full = $"Aurelia · {state}: {TrackTitle.Text}";
        return full.Length <= 127 ? full : full[..124] + "…";
    }

    private void UpdateTrayTooltip()
    {
        if (!_trayIconAdded || _trayHwnd == IntPtr.Zero || _closing) return;
        string tip = BuildTrayTooltip();
        if (string.Equals(tip, _lastTrayTooltip, StringComparison.Ordinal)) return;
        _lastTrayTooltip = tip;
        var data = new NotifyIconData
        {
            cbSize = (uint)Marshal.SizeOf<NotifyIconData>(),
            hWnd = _trayHwnd,
            uID = 1,
            uFlags = NifTip,
            szTip = tip
        };
        Shell_NotifyIconW(NimModify, ref data);
    }

    private void RemoveTrayIcon()
    {
        if (!_trayIconAdded || _trayHwnd == IntPtr.Zero) return;
        var data = new NotifyIconData
        {
            cbSize = (uint)Marshal.SizeOf<NotifyIconData>(),
            hWnd = _trayHwnd,
            uID = 1
        };
        Shell_NotifyIconW(NimDelete, ref data);
        _trayIconAdded = false;
    }

    private void DisposeTray()
    {
        _traySingleClickTimer?.Stop();
        if (_trayPopover is { } pop)
        {
            _trayPopover = null;
            pop.ForceClose();
        }
        RemoveTrayIcon();
        if (_trayIconHandle != IntPtr.Zero)
        {
            DestroyIcon(_trayIconHandle);
            _trayIconHandle = IntPtr.Zero;
        }
        if (_prevWndProc != IntPtr.Zero && _trayHwnd != IntPtr.Zero)
        {
            SetWindowLongPtr(_trayHwnd, GwlpWndProc, _prevWndProc);
            _prevWndProc = IntPtr.Zero;
        }
    }

    private IntPtr TrayWndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WmTrayCallback)
        {
            int mouseMsg = lParam.ToInt32() & 0xFFFF;
            if (mouseMsg == WmLButtonUp)
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (_closing || _traySingleClickTimer is null) return;
                    if (!_traySingleClickTimer.IsRunning)
                    {
                        _traySingleClickTimer.Start();
                    }
                });
            }
            else if (mouseMsg == WmLButtonDblClk)
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    _traySingleClickTimer?.Stop();
                    _trayPopover?.HidePopover();
                    RestoreFromTray();
                });
            }
            else if (mouseMsg == WmRButtonUp)
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    _traySingleClickTimer?.Stop();
                    _trayPopover?.HidePopover();
                    ShowTrayContextMenu();
                });
            }
            return IntPtr.Zero;
        }
        return CallWindowProcW(_prevWndProc, hwnd, msg, wParam, lParam);
    }

    private TrayPopoverWindow EnsureTrayPopover()
    {
        if (_trayPopover is not null) return _trayPopover;
        var pop = new TrayPopoverWindow();
        pop.PlayPauseRequested += () =>
        {
            if (PlayButton.IsEnabled) PlayClicked(PlayButton, new RoutedEventArgs());
        };
        pop.PreviousRequested += () =>
        {
            if (PlayerPrevious.IsEnabled) PreviousTrackClicked(PlayerPrevious, new RoutedEventArgs());
        };
        pop.NextRequested += () =>
        {
            if (PlayerNext.IsEnabled) NextTrackClicked(PlayerNext, new RoutedEventArgs());
        };
        pop.HeartRequested += () =>
        {
            if (PlayerFavorite.IsEnabled) FavoriteClicked(PlayerFavorite, new RoutedEventArgs());
        };
        pop.DacToggleRequested += () => ToggleOutputModeClicked(PlayerSignalButton, new RoutedEventArgs());
        pop.RestoreMainRequested += () =>
        {
            pop.HidePopover();
            RestoreFromTray();
        };
        pop.ExitAppRequested += ExitApplicationCompletely;
        pop.SeekRequested += seconds =>
        {
            if (Timeline.IsEnabled) Timeline.Value = seconds;
        };
        pop.VolumeRequested += percent =>
        {
            if (PlayerVolume.IsEnabled) PlayerVolume.Value = percent;
        };
        pop.JumpQueueRequested += async offset =>
        {
            if (_busy || _closing || _localQueue is null) return;
            var target = _localQueue.JumpToUpcoming(offset);
            if (target is null) return;
            _nowShownQueue = null;
            await PlayLocalFolderTrackAsync(_localQueue);
            SyncTrayPopover();
        };
        _trayPopover = pop;
        return pop;
    }

    private void ToggleTrayPopover()
    {
        if (_closing) return;
        var pop = EnsureTrayPopover();
        if (pop.IsPopoverOpen)
        {
            pop.HidePopover();
            return;
        }
        // Guard against immediate re-open when clicking tray icon deactivated the already-open popover on mousedown.
        if (pop.LastHiddenTicks > 0 && Stopwatch.GetElapsedTime(pop.LastHiddenTicks).TotalMilliseconds < 350)
        {
            return;
        }
        pop.UpdateState(BuildTrayPopoverState());
        pop.ShowNearTray();
    }

    private void SyncTrayPopover()
    {
        if (_closing) return;
        UpdateTrayTooltip();
        if (_trayPopover is { IsPopoverOpen: true } pop)
        {
            pop.UpdateState(BuildTrayPopoverState());
        }
    }

    private TrayPopoverState BuildTrayPopoverState()
    {
        var track = _player.Track;
        bool isPlaying = PlaybackIcon.Symbol == Symbol.Pause;
        bool isHiRes = track is not null && TrackFormat.IsHighResolution(track.Source.BitsPerSample, track.Source.SampleRate);
        bool isCdLossless = track is not null && !isHiRes && track.Source.QualityBadge == "CD Quality";
        bool isExclusive = _player.HasPlaybackSession && track?.OutputMode == PlaybackMode.Exclusive;
        double? sharedVol = !isExclusive && PlayerVolume.IsEnabled ? PlayerVolume.Value : null;

        var upcoming = _localQueue is not null
            ? _localQueue.GetUpcoming().Take(3)
                .Select((t, i) => new TrayPopoverQueueEntry(i, t.DisplayTitle, t.DisplayCredits, t.DisplayDuration))
                .ToArray()
            : _driveQueue is not null
                ? _driveQueue.GetUpcoming().Take(3)
                    .Select((t, i) => new TrayPopoverQueueEntry(i, t.Name, "Google Drive", ""))
                    .ToArray()
                : Array.Empty<TrayPopoverQueueEntry>();

        return new TrayPopoverState(
            Title: TrackTitle.Text,
            Artist: NowArtist.Text,
            Lyric: MiniCurrentLyric?.Visibility == Visibility.Visible ? MiniCurrentLyric.Text : "",
            Cover: NowCover.Source,
            IsPlaying: isPlaying,
            CanPlay: PlayButton.IsEnabled,
            CanPrev: PlayerPrevious.IsEnabled,
            CanNext: PlayerNext.IsEnabled,
            PositionSeconds: Timeline.Value,
            DurationSeconds: track?.Duration.TotalSeconds ?? 0,
            ElapsedText: Elapsed.Text,
            DurationText: Duration.Text,
            IsFavorite: PlayerFavorite.IsChecked == true,
            CanFavorite: PlayerFavorite.IsEnabled,
            DacLabel: PlayerOutputMode.Text,
            DacDotBrush: SidebarSignalDot.Fill,
            IsHiRes: isHiRes,
            IsCdLossless: isCdLossless,
            IsExclusive: isExclusive,
            SharedVolumePercent: sharedVol,
            Upcoming: upcoming);
    }

    private void RestoreFromTray()
    {
        _trayPopover?.HidePopover();
        AppWindow.Show();
        Activate();
    }

    private void ExitApplicationCompletely()
    {
        _forceExit = true;
        _trayPopover?.ForceClose();
        _trayPopover = null;
        RemoveTrayIcon();
        Close();
    }

    private void ShowTrayContextMenu()
    {
        IntPtr menu = CreatePopupMenu();
        if (menu == IntPtr.Zero) return;
        try
        {
            AppendMenuW(menu, MfString, (UIntPtr)1, "Mở cửa sổ Aurelia");
            AppendMenuW(menu, MfString, (UIntPtr)2, PlaybackIcon.Symbol == Symbol.Pause ? "Tạm dừng" : "Phát");
            AppendMenuW(menu, MfString, (UIntPtr)3, "Bài tiếp theo");
            AppendMenuW(menu, MfString, (UIntPtr)4, "Bài trước");
            AppendMenuW(menu, MfSeparator, UIntPtr.Zero, null);
            AppendMenuW(menu, MfString, (UIntPtr)5, _player.PreferExclusive
                ? "Chuyển sang WASAPI Shared"
                : "Chuyển sang Bit-perfect (Exclusive)");
            AppendMenuW(menu, MfSeparator, UIntPtr.Zero, null);
            AppendMenuW(menu, MfString, (UIntPtr)6, "Thoát hẳn Aurelia");

            GetCursorPos(out var pt);
            SetForegroundWindow(_trayHwnd);
            uint cmd = TrackPopupMenu(menu, TpmReturnCmd | TpmRightButton, pt.X, pt.Y, 0, _trayHwnd, IntPtr.Zero);
            switch (cmd)
            {
                case 1: RestoreFromTray(); break;
                case 2: if (PlayButton.IsEnabled) PlayClicked(PlayButton, new RoutedEventArgs()); break;
                case 3: if (PlayerNext.IsEnabled) NextTrackClicked(PlayerNext, new RoutedEventArgs()); break;
                case 4: if (PlayerPrevious.IsEnabled) PreviousTrackClicked(PlayerPrevious, new RoutedEventArgs()); break;
                case 5: ToggleOutputModeClicked(PlayerSignalButton, new RoutedEventArgs()); break;
                case 6: ExitApplicationCompletely(); break;
            }
        }
        finally
        {
            DestroyMenu(menu);
        }
    }
}
