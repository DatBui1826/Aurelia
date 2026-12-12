using System.Diagnostics;
using System.Runtime.InteropServices;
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
    private bool _trayIconAdded;
    private bool _minimizeToTrayOnClose;
    private bool _forceExit;

    private void InitializeTray()
    {
        try
        {
            _trayHwnd = WindowNative.GetWindowHandle(this);
            if (_trayHwnd == IntPtr.Zero) return;
            _trayWndProc = TrayWndProc;
            _prevWndProc = SetWindowLongPtr(_trayHwnd, GwlpWndProc, Marshal.GetFunctionPointerForDelegate(_trayWndProc));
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
            AppWindow.Hide();
        }
    }

    private void MinimizeToTrayToggled(object sender, RoutedEventArgs args)
    {
        if (sender is ToggleMenuFlyoutItem toggle)
        {
            _minimizeToTrayOnClose = toggle.IsChecked;
            if (_minimizeToTrayOnClose) EnsureTrayIcon();
            else RemoveTrayIcon();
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
        var data = new NotifyIconData
        {
            cbSize = (uint)Marshal.SizeOf<NotifyIconData>(),
            hWnd = _trayHwnd,
            uID = 1,
            uFlags = NifMessage | NifIcon | NifTip,
            uCallbackMessage = WmTrayCallback,
            hIcon = icon,
            szTip = "Aurelia — Lossless Music Player"
        };
        _trayIconAdded = Shell_NotifyIconW(NimAdd, ref data);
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
            if (mouseMsg is WmLButtonUp or WmLButtonDblClk)
            {
                DispatcherQueue.TryEnqueue(RestoreFromTray);
            }
            else if (mouseMsg == WmRButtonUp)
            {
                DispatcherQueue.TryEnqueue(ShowTrayContextMenu);
            }
            return IntPtr.Zero;
        }
        return CallWindowProcW(_prevWndProc, hwnd, msg, wParam, lParam);
    }

    private void RestoreFromTray()
    {
        AppWindow.Show();
        Activate();
    }

    private void ShowTrayContextMenu()
    {
        IntPtr menu = CreatePopupMenu();
        if (menu == IntPtr.Zero) return;
        try
        {
            AppendMenuW(menu, MfString, (UIntPtr)1, "Mở Aurelia");
            AppendMenuW(menu, MfString, (UIntPtr)2, PlaybackIcon.Symbol == Symbol.Pause ? "Tạm dừng" : "Phát");
            AppendMenuW(menu, MfString, (UIntPtr)3, "Bài tiếp theo");
            AppendMenuW(menu, MfSeparator, UIntPtr.Zero, null);
            AppendMenuW(menu, MfString, (UIntPtr)4, "Thoát hoàn toàn");

            GetCursorPos(out var pt);
            SetForegroundWindow(_trayHwnd);
            uint cmd = TrackPopupMenu(menu, TpmReturnCmd | TpmRightButton, pt.X, pt.Y, 0, _trayHwnd, IntPtr.Zero);
            switch (cmd)
            {
                case 1: RestoreFromTray(); break;
                case 2: if (PlayButton.IsEnabled) PlayClicked(PlayButton, new RoutedEventArgs()); break;
                case 3: if (PlayerNext.IsEnabled) NextTrackClicked(PlayerNext, new RoutedEventArgs()); break;
                case 4:
                    _forceExit = true;
                    RemoveTrayIcon();
                    Close();
                    break;
            }
        }
        finally
        {
            DestroyMenu(menu);
        }
    }
}
