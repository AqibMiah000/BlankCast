using System;
using System.Runtime.InteropServices;
using BlankCast.App.Interop;
using BlankCast.App.Services;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using WinRT.Interop;

namespace BlankCast.App.Views;

/// <summary>
/// Hardware-composited, hover-activated outward right-docked sidebar overlay window.
/// Floats beside the mirrored iPhone window so the entire phone screen stays visible.
/// </summary>
public sealed partial class SidebarOverlayWindow : Window
{
    public const double SidebarWidthDips = 256.0;
    public const double DockGapDips = 8.0;

    private readonly IntPtr _ownerHwnd;
    private readonly AppWindow _appWindow;
    private readonly IntPtr _hwnd;
    private bool _activatedOnce;
    private bool _suppressVolumeEvent;
    private RectInt32 _lastBounds;
    private byte _lastAlpha = 255;

    public IntPtr Handle => _hwnd;
    public bool IsShown { get; private set; }
    public RectInt32 CurrentBounds => _lastBounds;
    public SidebarDockSide CurrentDockSide { get; private set; } = SidebarDockSide.OutsideRight;

    public event Action? DisconnectRequested;
    public event Action? TogglePcControlRequested;
    public event Action? ToggleAspectRequested;
    public event Action? ToggleMiniModeRequested;
    public event Action? ToggleFullscreenRequested;
    public event Action? ToggleAudioOnlyRequested;
    public event Action? OpenSettingsRequested;
    public event Action? OpenShortcutsRequested;
    public event Action? ScreenshotRequested;
    public event Action? ToggleMuteRequested;
    public event Action<double>? VolumeChanged;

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

        // Associate owner HWND so it floats cleanly above MainWindow without stealing taskbar presence
        Win32Native.SetWindowLongPtrW(_hwnd, -8 /*GWLP_HWNDPARENT*/, _ownerHwnd);

        // Enable DWM layered alpha compositing + WS_EX_TOOLWINDOW (keeps out of Alt-Tab) for silky 60 FPS fade in/out
        long exStyle = Win32Native.GetWindowLongPtrW(_hwnd, Win32Native.GWL_EXSTYLE).ToInt64();
        Win32Native.SetWindowLongPtrW(
            _hwnd,
            Win32Native.GWL_EXSTYLE,
            new IntPtr(exStyle | Win32Native.WS_EX_LAYERED | Win32Native.WS_EX_TOOLWINDOW));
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
        bool audioOnly,
        double volume01,
        bool muted)
    {
        DeviceLabel.Text = string.IsNullOrWhiteSpace(deviceName) ? "iPhone" : deviceName;
        StreamInfoLabel.Text = string.IsNullOrWhiteSpace(streamInfo) ? "AirPlay Live" : streamInfo;

        PcControlBtn.Content = pcControlEnabled ? "PC Control: On (Ctrl+P)" : "PC Control: Off (Ctrl+P)";
        PcControlBtn.Background = pcControlEnabled
            ? new SolidColorBrush(Colors.White)
            : new SolidColorBrush(Colors.Transparent);
        PcControlBtn.Foreground = pcControlEnabled
            ? new SolidColorBrush(Colors.Black)
            : new SolidColorBrush(Colors.White);

        AspectBtn.Content = aspectFill ? "Aspect: Fill (Ctrl+A)" : "Aspect: Fit (Ctrl+A)";
        MiniModeBtn.Content = miniMode ? "Exit Mini Mode (Alt+T)" : "Always-on-Top Mini (Alt+T)";
        FullscreenBtn.Content = fullscreen ? "Exit Fullscreen (F11)" : "Fullscreen (F11)";
        AudioOnlyBtn.Content = audioOnly ? "Video Mode" : "Audio-Only Clock";

        int pct = (int)Math.Round(Math.Clamp(volume01, 0.0, 1.0) * 100.0);
        _suppressVolumeEvent = true;
        VolumeSlider.Value = pct;
        _suppressVolumeEvent = false;
        VolumePercentText.Text = muted ? "Muted" : $"{pct}%";

        MuteGlyph.Glyph = muted ? "\uE74F" : "\uE767";
        MuteBtn.Background = muted
            ? new SolidColorBrush(Colors.White)
            : new SolidColorBrush(Colors.Transparent);
        MuteGlyph.Foreground = muted
            ? new SolidColorBrush(Colors.Black)
            : new SolidColorBrush(Colors.White);
    }

    public void UpdateTelemetry(TelemetrySnapshot? snapshot, bool showTelemetry)
    {
        if (!showTelemetry || snapshot is null)
        {
            TelemetryCard.Visibility = Visibility.Collapsed;
            return;
        }

        TelemetryCard.Visibility = Visibility.Visible;
        string dec = string.IsNullOrWhiteSpace(snapshot.ActiveDecoder)
            ? "idle"
            : snapshot.ActiveDecoder.Split(' ')[0];
        string sink = string.IsNullOrWhiteSpace(snapshot.ActiveAudioSink)
            ? "none"
            : snapshot.ActiveAudioSink;
        TelemetryLine1.Text = $"{snapshot.EstimatedFps:F1} FPS · {dec}";
        TelemetryLine2.Text = $"Drops: {snapshot.FramesDroppedPruned} · {sink}";
    }

    public void SetScreenshotFeedback(string? message)
    {
        ScreenshotBtnText.Text = string.IsNullOrWhiteSpace(message)
            ? "Screenshot (Ctrl+S)"
            : message;
    }

    public void SetPresentation(double progress01, double dpiScale, int topOffsetPx, bool isFullscreen = false, bool reducedMotion = false)
    {
        double clamped = Math.Clamp(progress01, 0.0, 1.0);
        if (clamped <= 0.005)
        {
            HideImmediate();
            return;
        }

        if (!Win32Native.GetWindowRect(_ownerHwnd, out var ownerWinRect)) return;

        var ownerRect = new RectInt32(
            ownerWinRect.Left,
            ownerWinRect.Top,
            Math.Max(1, ownerWinRect.Right - ownerWinRect.Left),
            Math.Max(1, ownerWinRect.Bottom - ownerWinRect.Top));

        var ownerDisplay = DisplayArea.GetFromWindowId(_appWindow.Id, DisplayAreaFallback.Primary);
        var workArea = ownerDisplay.WorkArea;

        int sidebarW = Math.Max(220, (int)Math.Round(SidebarWidthDips * dpiScale));
        int gapPx = (int)Math.Round(DockGapDips * dpiScale);

        var (targetBounds, dockSide) = WindowGeometryHelper.ComputeSidebarBounds(
            ownerRect,
            workArea,
            sidebarW,
            gapPx,
            topOffsetPx,
            isFullscreen);

        CurrentDockSide = dockSide;
        bool useRoundedCard = (dockSide != SidebarDockSide.InsideRight);
        ContentPanel.CornerRadius = useRoundedCard ? new CornerRadius(16) : new CornerRadius(0);
        ContentPanel.BorderThickness = useRoundedCard ? new Thickness(1) : new Thickness(1, 0, 0, 0);

        if (targetBounds.X != _lastBounds.X || targetBounds.Y != _lastBounds.Y ||
            targetBounds.Width != _lastBounds.Width || targetBounds.Height != _lastBounds.Height)
        {
            _lastBounds = targetBounds;
            _appWindow.MoveAndResize(targetBounds);
            int cornerPx = useRoundedCard ? (int)Math.Round(16.0 * dpiScale) : 0;
            Win32Native.ApplyRoundedWindowRegion(_hwnd, targetBounds.Width, targetBounds.Height, cornerPx);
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

        // Cubic ease-out for alpha and outward slide (outward-right when OutsideRight)
        double inv = 1.0 - clamped;
        double eased = reducedMotion ? clamped : 1.0 - (inv * inv * inv);
        byte alpha = (byte)Math.Round(eased * 246.0);
        if (alpha != _lastAlpha)
        {
            _lastAlpha = alpha;
            Win32Native.SetLayeredWindowAttributes(_hwnd, 0, alpha, Win32Native.LWA_ALPHA);
        }

        if (reducedMotion)
        {
            SlideTransform.X = 0.0;
        }
        else if (dockSide == SidebarDockSide.OutsideRight)
        {
            SlideTransform.X = -(1.0 - eased) * 20.0;
        }
        else if (dockSide == SidebarDockSide.OutsideLeft)
        {
            SlideTransform.X = (1.0 - eased) * 20.0;
        }
        else
        {
            SlideTransform.X = (1.0 - eased) * 24.0;
        }
    }

    public void HideImmediate()
    {
        if (_lastAlpha != 0)
        {
            _lastAlpha = 0;
            Win32Native.SetLayeredWindowAttributes(_hwnd, 0, 0, Win32Native.LWA_ALPHA);
        }
        SlideTransform.X = CurrentDockSide == SidebarDockSide.OutsideRight ? -20.0 : 20.0;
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
    private void ShortcutsBtn_Click(object sender, RoutedEventArgs e) => OpenShortcutsRequested?.Invoke();
    private void ScreenshotBtn_Click(object sender, RoutedEventArgs e) => ScreenshotRequested?.Invoke();
    private void MuteBtn_Click(object sender, RoutedEventArgs e) => ToggleMuteRequested?.Invoke();

    private void VolumeSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_suppressVolumeEvent) return;
        VolumeChanged?.Invoke(Math.Clamp(e.NewValue / 100.0, 0.0, 1.0));
    }
}
