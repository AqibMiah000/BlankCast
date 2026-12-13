using System;
using BlankCast.App.Interop;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;
using WinRT.Interop;

namespace BlankCast.App.Views;

/// <summary>
/// Subtle click-through right-edge visual indicator during mirroring so users discover the hover sidebar.
/// </summary>
public sealed partial class EdgeHandleWindow : Window
{
    private const double HandleWidthDips = 10.0;
    private const double HandleHeightDips = 56.0;

    private readonly IntPtr _ownerHwnd;
    private readonly AppWindow _appWindow;
    private readonly IntPtr _hwnd;
    private bool _activatedOnce;
    private bool _isShown;
    private RectInt32 _lastBounds;
    private byte _lastAlpha;

    public EdgeHandleWindow(IntPtr ownerHwnd)
    {
        InitializeComponent();
        _ownerHwnd = ownerHwnd;
        _hwnd = WindowNative.GetWindowHandle(this);
        var windowId = Win32Interop.GetWindowIdFromWindow(_hwnd);
        _appWindow = AppWindow.GetFromWindowId(windowId);

        if (_appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsResizable = false;
            presenter.IsMinimizable = false;
            presenter.IsMaximizable = false;
            presenter.IsAlwaysOnTop = false;
        }

        Win32Native.SetWindowLongPtrW(_hwnd, -8 /*GWLP_HWNDPARENT*/, _ownerHwnd);

        long exStyle = Win32Native.GetWindowLongPtrW(_hwnd, Win32Native.GWL_EXSTYLE).ToInt64();
        Win32Native.SetWindowLongPtrW(
            _hwnd,
            Win32Native.GWL_EXSTYLE,
            new IntPtr(exStyle | Win32Native.WS_EX_LAYERED | Win32Native.WS_EX_TRANSPARENT | Win32Native.WS_EX_NOACTIVATE | Win32Native.WS_EX_TOOLWINDOW));
        Win32Native.SetLayeredWindowAttributes(_hwnd, 0, 0, Win32Native.LWA_ALPHA);
    }

    public void SetAlwaysOnTop(bool alwaysOnTop)
    {
        if (_appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = alwaysOnTop;
        }
    }

    public void SetPresentation(double opacity01, double dpiScale, int topOffsetPx)
    {
        double clamped = Math.Clamp(opacity01, 0.0, 1.0);
        if (clamped <= 0.02)
        {
            HideImmediate();
            return;
        }

        if (!Win32Native.GetClientRect(_ownerHwnd, out var clientRect)) return;
        var origin = new Win32Native.POINT { X = 0, Y = 0 };
        if (!Win32Native.ClientToScreen(_ownerHwnd, ref origin)) return;

        int clientW = Math.Max(1, clientRect.Right - clientRect.Left);
        int clientH = Math.Max(1, clientRect.Bottom - clientRect.Top);
        int w = Math.Max(8, (int)Math.Round(HandleWidthDips * dpiScale));
        int h = Math.Max(32, (int)Math.Round(HandleHeightDips * dpiScale));
        int y = origin.Y + topOffsetPx + Math.Max(0, (clientH - topOffsetPx - h) / 2);

        var target = new RectInt32(origin.X + clientW - w, y, w, h);
        if (target.X != _lastBounds.X || target.Y != _lastBounds.Y ||
            target.Width != _lastBounds.Width || target.Height != _lastBounds.Height)
        {
            _lastBounds = target;
            _appWindow.MoveAndResize(target);
        }

        if (!_isShown)
        {
            if (!_activatedOnce)
            {
                _activatedOnce = true;
                Activate();
            }
            _appWindow.Show(false);
            _isShown = true;
        }

        byte alpha = (byte)Math.Round(clamped * 86.0);
        if (alpha != _lastAlpha)
        {
            _lastAlpha = alpha;
            Win32Native.SetLayeredWindowAttributes(_hwnd, 0, alpha, Win32Native.LWA_ALPHA);
        }
    }

    public void HideImmediate()
    {
        if (_lastAlpha != 0)
        {
            _lastAlpha = 0;
            Win32Native.SetLayeredWindowAttributes(_hwnd, 0, 0, Win32Native.LWA_ALPHA);
        }
        if (_isShown)
        {
            _isShown = false;
            _appWindow.Hide();
        }
    }
}
