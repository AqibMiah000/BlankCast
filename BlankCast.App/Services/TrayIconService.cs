using System;
using System.IO;
using System.Runtime.InteropServices;
using BlankCast.App.Interop;

namespace BlankCast.App.Services;

public sealed class TrayIconService : IDisposable
{
    private const uint CallbackMessageId = Win32Native.WM_APP + 42;
    private const uint TrayIconId = 1;
    private const uint CmdShow = 1001;
    private const uint CmdSettings = 1002;
    private const uint CmdQuit = 1003;
    private const string WindowClassName = "BlankCastTrayHostWindow";

    private readonly Win32Native.WndProcDelegate _wndProc;
    private IntPtr _msgHwnd;
    private IntPtr _hIcon;
    private bool _classRegistered;
    private bool _added;
    private string _tooltip = "BlankCast · Ready to Connect";

    public event Action? ShowRequested;
    public event Action? SettingsRequested;
    public event Action? QuitRequested;

    public TrayIconService()
    {
        _wndProc = WndProc;
        CreateMessageWindow();
    }

    public void SetEnabled(bool enabled)
    {
        if (_msgHwnd == IntPtr.Zero) return;

        if (enabled && !_added)
        {
            EnsureIconLoaded();
            var nid = CreateNotifyData(Win32Native.NIF_MESSAGE | Win32Native.NIF_ICON | Win32Native.NIF_TIP);
            _added = Win32Native.Shell_NotifyIconW(Win32Native.NIM_ADD, ref nid);
        }
        else if (!enabled && _added)
        {
            var nid = CreateNotifyData(0);
            Win32Native.Shell_NotifyIconW(Win32Native.NIM_DELETE, ref nid);
            _added = false;
        }
    }

    public void UpdateTooltip(string tooltip)
    {
        _tooltip = string.IsNullOrWhiteSpace(tooltip) ? "BlankCast" : tooltip.Trim();
        if (_tooltip.Length > 120)
        {
            _tooltip = _tooltip[..120];
        }

        if (_added && _msgHwnd != IntPtr.Zero)
        {
            var nid = CreateNotifyData(Win32Native.NIF_TIP);
            Win32Native.Shell_NotifyIconW(Win32Native.NIM_MODIFY, ref nid);
        }
    }

    public void ShowBalloon(string title, string body)
    {
        if (!_added || _msgHwnd == IntPtr.Zero) return;
        var nid = CreateNotifyData(Win32Native.NIF_INFO);
        nid.szInfoTitle = title.Length > 60 ? title[..60] : title;
        nid.szInfo = body.Length > 240 ? body[..240] : body;
        nid.dwInfoFlags = Win32Native.NIIF_NONE;
        Win32Native.Shell_NotifyIconW(Win32Native.NIM_MODIFY, ref nid);
    }

    private Win32Native.NOTIFYICONDATAW CreateNotifyData(uint flags)
    {
        return new Win32Native.NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<Win32Native.NOTIFYICONDATAW>(),
            hWnd = _msgHwnd,
            uID = TrayIconId,
            uFlags = flags,
            uCallbackMessage = CallbackMessageId,
            hIcon = _hIcon,
            szTip = _tooltip,
            szInfo = string.Empty,
            szInfoTitle = string.Empty
        };
    }

    private void CreateMessageWindow()
    {
        IntPtr hInstance = Win32Native.GetModuleHandleW(null);
        var wc = new Win32Native.WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<Win32Native.WNDCLASSEXW>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = hInstance,
            lpszClassName = WindowClassName
        };

        if (Win32Native.RegisterClassExW(ref wc) != 0)
        {
            _classRegistered = true;
        }

        _msgHwnd = Win32Native.CreateWindowExW(
            0,
            WindowClassName,
            "BlankCastTray",
            0,
            0, 0, 0, 0,
            Win32Native.HWND_MESSAGE,
            IntPtr.Zero,
            hInstance,
            IntPtr.Zero);
    }

    private void EnsureIconLoaded()
    {
        if (_hIcon != IntPtr.Zero) return;
        string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "blankcast.ico");
        if (File.Exists(iconPath))
        {
            _hIcon = Win32Native.LoadImageW(
                IntPtr.Zero,
                iconPath,
                Win32Native.IMAGE_ICON,
                16,
                16,
                Win32Native.LR_LOADFROMFILE);
        }
    }

    private IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == CallbackMessageId)
        {
            uint mouseMsg = (uint)(lParam.ToInt64() & 0xFFFF);
            if (mouseMsg == Win32Native.WM_LBUTTONUP_MSG || mouseMsg == Win32Native.WM_LBUTTONDBLCLK)
            {
                ShowRequested?.Invoke();
                return IntPtr.Zero;
            }
            if (mouseMsg == Win32Native.WM_RBUTTONUP_MSG || mouseMsg == Win32Native.WM_CONTEXTMENU)
            {
                ShowContextMenu();
                return IntPtr.Zero;
            }
        }
        return Win32Native.DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private void ShowContextMenu()
    {
        if (_msgHwnd == IntPtr.Zero) return;
        IntPtr hMenu = Win32Native.CreatePopupMenu();
        if (hMenu == IntPtr.Zero) return;

        try
        {
            Win32Native.AppendMenuW(hMenu, Win32Native.MF_STRING, (UIntPtr)CmdShow, "Show BlankCast");
            Win32Native.AppendMenuW(hMenu, Win32Native.MF_STRING, (UIntPtr)CmdSettings, "Settings");
            Win32Native.AppendMenuW(hMenu, Win32Native.MF_SEPARATOR, UIntPtr.Zero, null);
            Win32Native.AppendMenuW(hMenu, Win32Native.MF_STRING, (UIntPtr)CmdQuit, "Quit BlankCast");

            Win32Native.GetCursorPos(out var pt);
            Win32Native.SetForegroundWindow(_msgHwnd);
            uint cmd = Win32Native.TrackPopupMenuEx(
                hMenu,
                Win32Native.TPM_RIGHTBUTTON | Win32Native.TPM_RETURNCMD,
                pt.X,
                pt.Y,
                _msgHwnd,
                IntPtr.Zero);

            switch (cmd)
            {
                case CmdShow:
                    ShowRequested?.Invoke();
                    break;
                case CmdSettings:
                    SettingsRequested?.Invoke();
                    break;
                case CmdQuit:
                    QuitRequested?.Invoke();
                    break;
            }
        }
        finally
        {
            Win32Native.DestroyMenu(hMenu);
        }
    }

    public void Dispose()
    {
        SetEnabled(false);

        if (_hIcon != IntPtr.Zero)
        {
            Win32Native.DestroyIcon(_hIcon);
            _hIcon = IntPtr.Zero;
        }
        if (_msgHwnd != IntPtr.Zero)
        {
            Win32Native.DestroyWindow(_msgHwnd);
            _msgHwnd = IntPtr.Zero;
        }
        if (_classRegistered)
        {
            Win32Native.UnregisterClassW(WindowClassName, Win32Native.GetModuleHandleW(null));
            _classRegistered = false;
        }
    }
}
