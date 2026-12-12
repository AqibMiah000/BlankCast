using System;
using System.Runtime.InteropServices;
using BlankCast.App.Interop;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using WinRT.Interop;

namespace BlankCast.App.Views;

/// <summary>
/// Hardware-composited, hover-activated right-edge sidebar overlay window.
/// Uses WS_EX_LAYERED alpha + TranslateTransform slide driven by a 60Hz cursor hysteresis loop.
/// </summary>
public sealed partial class SidebarOverlayWindow : Window
{
    public const double SidebarWidthDips = 248.0;

    private readonly IntPtr _ownerHwnd;
    private readonly AppWindow _appWindow;
    private readonly IntPtr _hwnd;
    private bool _activatedOnce;
    private RectInt32 _lastBounds;
    private byte _lastAlpha = 255;

    public IntPtr Handle => _hwnd;
    public bool IsShown { get; private set; }

    public event Action? DisconnectRequested;
    public event Action? TogglePcControlRequested;
    public event Action? ToggleAspectRequested;
    public event Action? ToggleMiniModeRequested;
    public event Action? ToggleFullscreenRequested;
    public event Action? ToggleAudioOnlyRequested;
    public event Action? OpenSettingsRequested;

    public SidebarOverlayWindow(IntPtr ownerHwnd)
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
        _appWindow.IsShownInSwitchers = false;

        // Associate owner HWND so it floats cleanly above MainWindow without stealing taskbar presence
        Win32Native.SetWindowLongPtrW(_hwnd, -8 /*GWLP_HWNDPARENT*/, _ownerHwnd);

        // Enable DWM layered alpha compositing for silky 60 FPS fade in/out
        long exStyle = Win32Native.GetWindowLongPtrW(_hwnd, Win32Native.GWL_EXSTYLE).ToInt64();
        Win32Native.SetWindowLongPtrW(_hwnd, Win32Native.GWL_EXSTYLE, new IntPtr(exStyle | Win32Native.WS_EX_LAYERED));
        Win32Native.SetLayeredWindowAttributes(_hwnd, 0, 0, Win32Native.LWA_ALPHA);
        _lastAlpha = 0;
    }

    public void SetAlwaysOnTop(bool alwaysOnTop)
    {
        if (_appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = alwaysOnTop;
        }
    }

    public void UpdateState(
        string deviceName,
        string streamInfo,
        bool pcControlEnabled,
        bool aspectFill,
        bool miniMode,
        bool fullscreen,
        bool audioOnly)
    {
        DeviceLabel.Text = string.IsNullOrWhiteSpace(deviceName) ? "iPhone" : deviceName;
        StreamInfoLabel.Text = string.IsNullOrWhiteSpace(streamInfo) ? "AirPlay Live" : streamInfo;

        PcControlBtn.Content = pcControlEnabled ? "PC Control: On" : "PC Control: Off";
        PcControlBtn.Background = pcControlEnabled
            ? new SolidColorBrush(Colors.White)
            : new SolidColorBrush(Colors.Transparent);
        PcControlBtn.Foreground = pcControlEnabled
            ? new SolidColorBrush(Colors.Black)
            : new SolidColorBrush(Colors.White);

        AspectBtn.Content = aspectFill ? "Aspect: Fill" : "Aspect: Fit";
        MiniModeBtn.Content = miniMode ? "Exit Mini Mode (Alt+T)" : "Always-on-Top Mini (Alt+T)";
        FullscreenBtn.Content = fullscreen ? "Exit Fullscreen (F11)" : "Fullscreen (F11)";
        AudioOnlyBtn.Content = audioOnly ? "Video Mode" : "Audio-Only Clock";
    }

    public void SetPresentation(double progress01, double dpiScale, int topOffsetPx)
    {
        double clamped = Math.Clamp(progress01, 0.0, 1.0);
        if (clamped <= 0.005)
        {
            HideImmediate();
            return;
        }

        if (!Win32Native.GetClientRect(_ownerHwnd, out var clientRect)) return;
        var origin = new Win32Native.POINT { X = 0, Y = 0 };
        if (!Win32Native.ClientToScreen(_ownerHwnd, ref origin)) return;

        int clientW = Math.Max(1, clientRect.Right - clientRect.Left);
        int clientH = Math.Max(1, clientRect.Bottom - clientRect.Top);
        int sidebarW = Math.Min(clientW, Math.Max(200, (int)Math.Round(SidebarWidthDips * dpiScale)));
        int sidebarH = Math.Max(120, clientH - topOffsetPx);

        var targetBounds = new RectInt32(
            origin.X + clientW - sidebarW,
            origin.Y + topOffsetPx,
            sidebarW,
            sidebarH);

        if (targetBounds.X != _lastBounds.X || targetBounds.Y != _lastBounds.Y ||
            targetBounds.Width != _lastBounds.Width || targetBounds.Height != _lastBounds.Height)
        {
            _lastBounds = targetBounds;
            _appWindow.MoveAndResize(targetBounds);
        }

        if (!IsShown)
        {
            if (!_activatedOnce)
            {
                _activatedOnce = true;
                Activate();
            }
            _appWindow.Show(false);
            IsShown = true;
        }

        // Cubic ease-out for alpha and horizontal slide
        double inv = 1.0 - clamped;
        double eased = 1.0 - (inv * inv * inv);
        byte alpha = (byte)Math.Round(eased * 246.0);
        if (alpha != _lastAlpha)
        {
            _lastAlpha = alpha;
            Win32Native.SetLayeredWindowAttributes(_hwnd, 0, alpha, Win32Native.LWA_ALPHA);
        }

        SlideTransform.X = (1.0 - eased) * 24.0;
    }

    public void HideImmediate()
    {
        if (_lastAlpha != 0)
        {
            _lastAlpha = 0;
            Win32Native.SetLayeredWindowAttributes(_hwnd, 0, 0, Win32Native.LWA_ALPHA);
        }
        SlideTransform.X = 24.0;
        if (IsShown)
        {
            IsShown = false;
            _appWindow.Hide();
        }
    }

    private void DisconnectBtn_Click(object sender, RoutedEventArgs e) => DisconnectRequested?.Invoke();
    private void PcControlBtn_Click(object sender, RoutedEventArgs e) => TogglePcControlRequested?.Invoke();
    private void AspectBtn_Click(object sender, RoutedEventArgs e) => ToggleAspectRequested?.Invoke();
    private void MiniModeBtn_Click(object sender, RoutedEventArgs e) => ToggleMiniModeRequested?.Invoke();
    private void FullscreenBtn_Click(object sender, RoutedEventArgs e) => ToggleFullscreenRequested?.Invoke();
    private void AudioOnlyBtn_Click(object sender, RoutedEventArgs e) => ToggleAudioOnlyRequested?.Invoke();
    private void SettingsBtn_Click(object sender, RoutedEventArgs e) => OpenSettingsRequested?.Invoke();
}
