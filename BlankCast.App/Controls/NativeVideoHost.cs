using System;
using System.Runtime.InteropServices;
using BlankCast.App.Input;
using BlankCast.App.Interop;

namespace BlankCast.App.Controls;

/// <summary>
/// Manages a borderless Win32 child HWND parented to the WinUI 3 window so GStreamer's
/// d3d11videosink / d3d12videosink renders directly into a zero-copy DXGI flip-model swapchain.
/// Also captures raw Win32 mouse/keyboard events for sub-5ms BLE HID reverse control and
/// detects top-edge mouse proximity for the auto-hiding floating toolbar.
/// </summary>
public sealed class NativeVideoHost : IDisposable
{
    private readonly IntPtr _parentHwnd;
    private readonly ViewportInputMapper _inputMapper;

    private IntPtr _childHwnd = IntPtr.Zero;
    private IntPtr _prevWndProc = IntPtr.Zero;
    private Win32Native.WndProcDelegate? _wndProcDelegate;
    private readonly IntPtr _blackBrush;

    private bool _visible;
    private int _widthPx;
    private int _heightPx;
    private int _cornerRadiusPx;

    public IntPtr Handle => _childHwnd;

    public event Action<int, int>? Resized;
    public event Action<double, double>? PointerActivity;
    public event Action? DragWindowRequested;
    public event Func<int, bool, bool, bool, bool>? AppShortcutRequested;

    public NativeVideoHost(IntPtr parentHwnd, ViewportInputMapper inputMapper)
    {
        _parentHwnd = parentHwnd;
        _inputMapper = inputMapper;
        _blackBrush = Win32Native.GetStockObject(Win32Native.BLACK_BRUSH);
        CreateChildWindow();
    }

    private void CreateChildWindow()
    {
        uint style = Win32Native.WS_CHILD | Win32Native.WS_CLIPSIBLINGS;
        IntPtr hInstance = Win32Native.GetModuleHandleW(null);

        _childHwnd = Win32Native.CreateWindowExW(
            0,
            "Static",
            "BlankCastVideoSurface",
            style,
            0, 0, 1, 1,
            _parentHwnd,
            IntPtr.Zero,
            hInstance,
            IntPtr.Zero);

        if (_childHwnd == IntPtr.Zero)
        {
            throw new InvalidOperationException($"Failed to create child video HWND (Win32 error {Marshal.GetLastWin32Error()}).");
        }

        _wndProcDelegate = ChildWndProc;
        IntPtr procPtr = Marshal.GetFunctionPointerForDelegate(_wndProcDelegate);
        _prevWndProc = Win32Native.SetWindowLongPtrW(_childHwnd, Win32Native.GWLP_WNDPROC, procPtr);
    }

    public void SetBounds(int xPx, int yPx, int widthPx, int heightPx, bool visible)
    {
        if (_childHwnd == IntPtr.Zero) return;

        _widthPx = Math.Max(1, widthPx);
        _heightPx = Math.Max(1, heightPx);
        _visible = visible;

        uint flags = Win32Native.SWP_NOZORDER | Win32Native.SWP_NOACTIVATE |
                     (visible ? Win32Native.SWP_SHOWWINDOW : Win32Native.SWP_HIDEWINDOW);

        Win32Native.SetWindowPos(_childHwnd, IntPtr.Zero, xPx, yPx, _widthPx, _heightPx, flags);
        Win32Native.ApplyRoundedWindowRegion(_childHwnd, _widthPx, _heightPx, _cornerRadiusPx);

        double dpiScale = GetDpiScale();
        _inputMapper.UpdateViewport(_widthPx, _heightPx, dpiScale);
        Resized?.Invoke(_widthPx, _heightPx);
    }

    public void SetCornerRadius(int radiusPx)
    {
        int clamped = Math.Max(0, radiusPx);
        if (_cornerRadiusPx == clamped && _childHwnd != IntPtr.Zero)
        {
            return;
        }
        _cornerRadiusPx = clamped;
        if (_childHwnd != IntPtr.Zero && _widthPx > 0 && _heightPx > 0)
        {
            Win32Native.ApplyRoundedWindowRegion(_childHwnd, _widthPx, _heightPx, _cornerRadiusPx);
        }
    }

    public void SetVisible(bool visible)
    {
        if (_childHwnd == IntPtr.Zero || _visible == visible) return;
        _visible = visible;
        Win32Native.ShowWindow(_childHwnd, visible ? Win32Native.SW_SHOWNOACTIVATE : Win32Native.SW_HIDE);
    }

    public double GetDpiScale()
    {
        if (_childHwnd == IntPtr.Zero) return 1.0;
        uint dpi = Win32Native.GetDpiForWindow(_childHwnd);
        return dpi > 0 ? dpi / 96.0 : 1.0;
    }

    private IntPtr ChildWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case Win32Native.WM_ERASEBKGND:
            {
                if (Win32Native.GetClientRect(hWnd, out var rc))
                {
                    Win32Native.FillRect(wParam, ref rc, _blackBrush);
                }
                return new IntPtr(1);
            }

            case Win32Native.WM_SIZE:
            {
                int w = Win32Native.SignedLowWord(lParam);
                int h = Win32Native.SignedHighWord(lParam);
                if (w > 0 && h > 0)
                {
                    _widthPx = w;
                    _heightPx = h;
                    Win32Native.ApplyRoundedWindowRegion(hWnd, w, h, _cornerRadiusPx);
                    _inputMapper.UpdateViewport(w, h, GetDpiScale());
                    Resized?.Invoke(w, h);
                }
                break;
            }

            case Win32Native.WM_MOUSEMOVE:
            {
                int x = Win32Native.SignedLowWord(lParam);
                int y = Win32Native.SignedHighWord(lParam);
                double scale = GetDpiScale();
                PointerActivity?.Invoke(x / scale, y / scale);
                _inputMapper.OnMouseMove(x, y);
                return IntPtr.Zero;
            }

            case Win32Native.WM_LBUTTONDOWN:
            {
                Win32Native.SetFocus(hWnd);
                int x = Win32Native.SignedLowWord(lParam);
                int y = Win32Native.SignedHighWord(lParam);
                if (!_inputMapper.Enabled)
                {
                    // When PC Control is toggled off, allow dragging the frameless window from the video surface
                    DragWindowRequested?.Invoke();
                }
                else
                {
                    _inputMapper.OnLeftButtonDown(x, y);
                }
                return IntPtr.Zero;
            }

            case Win32Native.WM_LBUTTONUP:
            {
                int x = Win32Native.SignedLowWord(lParam);
                int y = Win32Native.SignedHighWord(lParam);
                _inputMapper.OnLeftButtonUp(x, y);
                return IntPtr.Zero;
            }

            case Win32Native.WM_RBUTTONDOWN:
            {
                Win32Native.SetFocus(hWnd);
                _inputMapper.OnRightButtonDown();
                return IntPtr.Zero;
            }

            case Win32Native.WM_MOUSEWHEEL:
            {
                int delta = Win32Native.SignedHighWord(wParam);
                _inputMapper.OnMouseWheel(delta, horizontal: false);
                return IntPtr.Zero;
            }

            case Win32Native.WM_MOUSEHWHEEL:
            {
                int delta = Win32Native.SignedHighWord(wParam);
                _inputMapper.OnMouseWheel(delta, horizontal: true);
                return IntPtr.Zero;
            }

            case Win32Native.WM_KEYDOWN:
            case Win32Native.WM_SYSKEYDOWN:
            {
                int vk = (int)(wParam.ToInt64() & 0xFF);
                bool ctrl = IsKeyDown(0x11);
                bool alt = IsKeyDown(0x12);
                bool shift = IsKeyDown(0x10);
                if (AppShortcutRequested is not null && AppShortcutRequested.Invoke(vk, ctrl, alt, shift))
                {
                    return IntPtr.Zero;
                }
                ForwardKey(vk, isKeyDown: true);
                return IntPtr.Zero;
            }

            case Win32Native.WM_KEYUP:
            case Win32Native.WM_SYSKEYUP:
            {
                int vk = (int)(wParam.ToInt64() & 0xFF);
                ForwardKey(vk, isKeyDown: false);
                return IntPtr.Zero;
            }
        }

        if (_prevWndProc != IntPtr.Zero)
        {
            return Win32Native.CallWindowProcW(_prevWndProc, hWnd, msg, wParam, lParam);
        }
        return Win32Native.DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private void ForwardKey(int vk, bool isKeyDown)
    {
        bool winHeld = IsKeyDown(0x5B) || IsKeyDown(0x5C);
        bool ctrlHeld = IsKeyDown(0x11);
        bool shiftHeld = IsKeyDown(0x10);
        bool altHeld = IsKeyDown(0x12);
        _inputMapper.OnKeyEvent(vk, isKeyDown, winHeld, ctrlHeld, shiftHeld, altHeld);
    }

    private static bool IsKeyDown(int vk) => (Win32Native.GetKeyState(vk) & 0x8000) != 0;

    public void Dispose()
    {
        if (_childHwnd != IntPtr.Zero)
        {
            if (_prevWndProc != IntPtr.Zero)
            {
                Win32Native.SetWindowLongPtrW(_childHwnd, Win32Native.GWLP_WNDPROC, _prevWndProc);
                _prevWndProc = IntPtr.Zero;
            }
            Win32Native.DestroyWindow(_childHwnd);
            _childHwnd = IntPtr.Zero;
        }
        _wndProcDelegate = null;
    }
}
