using System;
using System.Runtime.InteropServices;
using BlankCast.App.Interop;
using BlankCast.App.Services;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;
using WinRT.Interop;

namespace BlankCast.App.Views;

/// <summary>
/// Standalone borderless rounded settings window floated beside the mirrored iPhone window
/// so settings stay spacious and unclipped while video continues playing live.
/// </summary>
public sealed partial class SettingsWindow : Window
{
    private readonly IntPtr _ownerHwnd;
    private readonly AppWindow _appWindow;
    private readonly IntPtr _hwnd;
    private bool _activatedOnce;

    public bool IsShown { get; private set; }

    public event Action<AppSettings>? SettingsSaved;
    public event Action? ClosedRequested;

    public SettingsWindow(IntPtr ownerHwnd)
    {
        InitializeComponent();
        _ownerHwnd = ownerHwnd;
        _hwnd = WindowNative.GetWindowHandle(this);
        var windowId = Win32Interop.GetWindowIdFromWindow(_hwnd);
        _appWindow = AppWindow.GetFromWindowId(windowId);

        if (_appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsResizable = false;
            presenter.IsMinimizable = false;
            presenter.IsMaximizable = false;
            presenter.SetBorderAndTitleBar(false, false);
        }

        Win32Native.SetWindowLongPtrW(_hwnd, -8 /*GWLP_HWNDPARENT*/, _ownerHwnd);
        long exStyle = Win32Native.GetWindowLongPtrW(_hwnd, Win32Native.GWL_EXSTYLE).ToInt64();
        Win32Native.SetWindowLongPtrW(_hwnd, Win32Native.GWL_EXSTYLE, new IntPtr(exStyle | Win32Native.WS_EX_TOOLWINDOW));
        Win32Native.ApplyOledDwmChrome(_hwnd, roundCorners: true);

        Drawer.SetStandaloneMode(true);
        Drawer.SettingsSaved += s => SettingsSaved?.Invoke(s);
        Drawer.Closed += () => ClosedRequested?.Invoke();
        Drawer.DragHeaderRequested += () =>
        {
            ReleaseCapture();
            SendMessageW(_hwnd, 0x00A1 /*WM_NCLBUTTONDOWN*/, new IntPtr(2 /*HTCAPTION*/), IntPtr.Zero);
        };
    }

    public void SetAlwaysOnTop(bool alwaysOnTop)
    {
        if (_appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = alwaysOnTop;
        }
    }

    public void Open(AppSettings settings, double dpiScale)
    {
        if (dpiScale <= 0.1) dpiScale = 1.0;
        Drawer.LoadFrom(settings);

        var workArea = DisplayArea.GetFromWindowId(_appWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        int w = Math.Min(workArea.Width, Math.Max(340, (int)Math.Round(400.0 * dpiScale)));
        int h = Math.Min(workArea.Height, Math.Max(460, (int)Math.Round(660.0 * dpiScale)));

        RectInt32 target;
        if (Win32Native.GetVisibleWindowRect(_ownerHwnd, out var ownerWin))
        {
            var ownerRect = new RectInt32(
                ownerWin.Left,
                ownerWin.Top,
                Math.Max(1, ownerWin.Right - ownerWin.Left),
                Math.Max(1, ownerWin.Bottom - ownerWin.Top));

            int gap = (int)Math.Round(10.0 * dpiScale);
            var (docked, _) = WindowGeometryHelper.ComputeSidebarBounds(ownerRect, workArea, w, gap, 0, isFullscreen: false);
            int y = Math.Clamp(ownerRect.Y, workArea.Y, Math.Max(workArea.Y, workArea.Y + workArea.Height - h));
            target = new RectInt32(docked.X, y, w, h);
        }
        else
        {
            target = WindowGeometryHelper.ValidateRestoredBounds(null, null, null, null, workArea, w, h);
        }

        _appWindow.MoveAndResize(target);
        Win32Native.ApplyOledDwmChrome(_hwnd, roundCorners: true);

        if (!_activatedOnce)
        {
            _activatedOnce = true;
            Activate();
        }
        _appWindow.Show(true);
        IsShown = true;
    }

    public void HideWindow()
    {
        if (IsShown)
        {
            IsShown = false;
            _appWindow.Hide();
        }
    }

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
}
