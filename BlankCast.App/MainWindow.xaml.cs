using System;
using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using BlankCast.App.Controls;
using BlankCast.App.Input;
using BlankCast.App.Interop;
using BlankCast.App.Services;
using BlankCast.App.Views;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Storage;
using Windows.System;
using Windows.UI.ViewManagement;
using WinRT.Interop;

namespace BlankCast.App;

public sealed partial class MainWindow : Window
{
    private readonly IntPtr _hwnd;
    private readonly uint _currentPid;
    private readonly AppWindow _appWindow;
    private readonly SettingsStore _settingsStore = new();
    private AppSettings _settings;

    private readonly BluetoothHidPeripheralService _bleHid = new();
    private readonly ViewportInputMapper _inputMapper;
    private readonly UxPlayService _uxPlay = new();
    private readonly NativeVideoHost _videoHost;
    private readonly SidebarOverlayWindow _sidebarOverlay;
    private readonly EdgeHandleWindow _edgeHandle;
    private readonly SettingsWindow _settingsWindow;
    private readonly TrayIconService _trayIcon = new();
    private readonly UISettings _uiSettings = new();

    private readonly DispatcherTimer _sidebarAnimTimer;
    private readonly DispatcherTimer _networkTimer;
    private readonly DispatcherTimer _telemetryTimer;

    private bool _isMirroring;
    private bool _hasVideoStream;
    private bool _isAudioOnly;
    private bool _isFullscreen;
    private bool _isMiniMode;
    private bool _isSettingsOpen;
    private bool _isShortcutsOpen;
    private bool _isExplicitExit;
    private bool _isHiddenInTray;
    private bool _trayBalloonShown;

    private bool _sidebarPinnedOpen;
    private bool _sidebarTargetOpen;
    private double _sidebarProgress;
    private long _sidebarOutSinceTicks;
    private long _lastMouseMoveTicks;
    private Win32Native.POINT _lastCursorPos;

    private RectInt32 _savedNormalBounds = new(160, 100, 1060, 700);
    private string? _statusToastText;

    public bool StartHiddenInTray { get; }

    public MainWindow(bool startInBackground = false)
    {
        InitializeComponent();

        _hwnd = WindowNative.GetWindowHandle(this);
        _currentPid = (uint)Environment.ProcessId;
        var windowId = Win32Interop.GetWindowIdFromWindow(_hwnd);
        _appWindow = AppWindow.GetFromWindowId(windowId);

        _settings = _settingsStore.Load();
        StartHiddenInTray = startInBackground && _settings.EnableSystemTray;
        _isHiddenInTray = StartHiddenInTray;

        _inputMapper = new ViewportInputMapper(_bleHid) { Enabled = _settings.PcControlEnabled };
        _videoHost = new NativeVideoHost(_hwnd, _inputMapper);
        _sidebarOverlay = new SidebarOverlayWindow(_hwnd);
        _edgeHandle = new EdgeHandleWindow(_hwnd);
        _settingsWindow = new SettingsWindow(_hwnd);

        _sidebarAnimTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _sidebarAnimTimer.Tick += SidebarAnimTimer_Tick;

        _networkTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _networkTimer.Tick += (_, _) => RefreshNetworkBand();

        _telemetryTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _telemetryTimer.Tick += (_, _) => RefreshTelemetryHud();

        ConfigureWindowChrome();
        ApplySystemServices();
        WireEvents();

        Closed += MainWindow_Closed;
        _ = InitializeServicesAsync();
    }

    private void ConfigureWindowChrome()
    {
        string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "blankcast.ico");
        if (File.Exists(iconPath))
        {
            _appWindow.SetIcon(iconPath);
        }

        var workArea = DisplayArea.GetFromWindowId(_appWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        _savedNormalBounds = WindowGeometryHelper.ValidateRestoredBounds(
            _settings.WindowX,
            _settings.WindowY,
            _settings.WindowWidth,
            _settings.WindowHeight,
            workArea,
            1060,
            700);
        _appWindow.MoveAndResize(_savedNormalBounds);
        ApplyCustomTitleBar(visible: true);
    }

    private void ApplySystemServices()
    {
        _trayIcon.SetEnabled(_settings.EnableSystemTray);
        StartupRegistrationService.Apply(_settings.RunAtStartup);
        _ = RefreshTelemetryTimerState();
    }

    private bool IsMaximizedWindow() =>
        _appWindow.Presenter is OverlappedPresenter p && p.State == OverlappedPresenterState.Maximized;

    private bool IsCurvedMirroringActive() =>
        _isMirroring && !_isFullscreen && !IsMaximizedWindow();

    private void UpdateWindowCornerShape()
    {
        bool curved = IsCurvedMirroringActive();
        double scale = _videoHost.GetDpiScale();
        if (scale <= 0.1) scale = 1.0;

        if (!curved)
        {
            Win32Native.ApplyRoundedWindowRegion(_hwnd, 0, 0, 0);
            WindowFrameBorder.CornerRadius = new CornerRadius(0);
            WindowFrameBorder.BorderThickness = new Thickness(0);
            WindowFrameBorder.BorderBrush = new SolidColorBrush(Colors.Transparent);
            _videoHost.SetCornerRadius(0);
            return;
        }

        if (!Win32Native.GetWindowRect(_hwnd, out var winRect)) return;
        int winW = Math.Max(1, winRect.Right - winRect.Left);
        int winH = Math.Max(1, winRect.Bottom - winRect.Top);

        int outerRadiusPx = Math.Clamp((int)Math.Round(Math.Min(winW, winH) * 0.072), 20, 32);
        int bezelPx = (int)Math.Round(2.0 * scale);
        int innerRadiusPx = Math.Max(14, outerRadiusPx - bezelPx);

        Win32Native.ApplyRoundedWindowRegion(_hwnd, winW, winH, outerRadiusPx);
        WindowFrameBorder.CornerRadius = new CornerRadius(outerRadiusPx / scale);
        WindowFrameBorder.BorderThickness = new Thickness(1);
        WindowFrameBorder.BorderBrush = new SolidColorBrush(ColorHelper.FromArgb(255, 31, 31, 31));
        _videoHost.SetCornerRadius(innerRadiusPx);
    }

    private void ApplyCustomTitleBar(bool visible)
    {
        if (!visible)
        {
            TitleBarRow.Height = new GridLength(0);
            CustomTitleBar.Visibility = Visibility.Collapsed;
            MirrorWindowControls.Visibility = Visibility.Collapsed;
            ExtendsContentIntoTitleBar = false;
            UpdateWindowCornerShape();
            return;
        }

        if (_isMirroring)
        {
            bool maximized = IsMaximizedWindow();
            TitleBarRow.Height = new GridLength(32);
            CustomTitleBar.Visibility = Visibility.Visible;
            CustomTitleBar.BorderThickness = new Thickness(0);
            TitleBarLabelPanel.Margin = maximized
                ? new Thickness(14, 0, 118, 0)
                : new Thickness(18, 0, 104, 0);
            MirrorWindowControls.Visibility = Visibility.Visible;
            MirrorMaxGlyph.Glyph = maximized ? "\uE923" : "\uE922";
            ExtendsContentIntoTitleBar = false;

            if (_appWindow.Presenter is OverlappedPresenter presenter)
            {
                if (maximized)
                {
                    presenter.SetBorderAndTitleBar(true, false);
                    presenter.IsResizable = true;
                }
                else
                {
                    // Remove WS_THICKFRAME non-client border completely so no gray/white outer edge renders
                    presenter.IsResizable = false;
                    presenter.SetBorderAndTitleBar(false, false);
                }
            }
            UpdateWindowCornerShape();
            return;
        }

        TitleBarRow.Height = new GridLength(32);
        CustomTitleBar.Visibility = Visibility.Visible;
        CustomTitleBar.BorderThickness = new Thickness(0, 0, 0, 1);
        TitleBarLabelPanel.Margin = new Thickness(14, 0, 140, 0);
        MirrorWindowControls.Visibility = Visibility.Collapsed;
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(CustomTitleBar);

        if (_appWindow.Presenter is OverlappedPresenter idlePresenter)
        {
            idlePresenter.SetBorderAndTitleBar(true, true);
            idlePresenter.IsResizable = true;
        }

        if (AppWindowTitleBar.IsCustomizationSupported())
        {
            var tb = _appWindow.TitleBar;
            tb.BackgroundColor = Colors.Black;
            tb.InactiveBackgroundColor = Colors.Black;
            tb.ButtonBackgroundColor = Colors.Black;
            tb.ButtonInactiveBackgroundColor = Colors.Black;
            tb.ButtonForegroundColor = Colors.White;
            tb.ButtonHoverBackgroundColor = ColorHelper.FromArgb(255, 26, 26, 26);
            tb.ButtonHoverForegroundColor = Colors.White;
        }
        UpdateWindowCornerShape();
    }

    private void CustomTitleBar_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!_isMirroring || _isFullscreen) return;
        ReleaseCapture();
        SendMessageW(_hwnd, 0x00A1 /*WM_NCLBUTTONDOWN*/, new IntPtr(2 /*HTCAPTION*/), IntPtr.Zero);
    }

    private void CustomTitleBar_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (!_isMirroring || _isFullscreen) return;
        ToggleMaximizeWindow();
    }

    private void MirrorMinBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_appWindow.Presenter is OverlappedPresenter p)
        {
            p.Minimize();
        }
    }

    private void MirrorMaxBtn_Click(object sender, RoutedEventArgs e) => ToggleMaximizeWindow();

    private void MirrorCloseBtn_Click(object sender, RoutedEventArgs e) => Close();

    private void ToggleMaximizeWindow()
    {
        if (_appWindow.Presenter is not OverlappedPresenter p) return;
        if (p.State == OverlappedPresenterState.Maximized)
        {
            p.Restore();
        }
        else
        {
            p.SetBorderAndTitleBar(true, false);
            p.IsResizable = true;
            p.Maximize();
        }
        ApplyCustomTitleBar(visible: !_isFullscreen);
    }

    private void WireEvents()
    {
        IdleViewControl.SettingsRequested += OpenSettings;
        IdleViewControl.ShortcutsRequested += OpenShortcuts;
        IdleViewControl.RetryBluetoothRequested += () => _ = _bleHid.StartAsync();
        IdleViewControl.UpdateClicked += OpenUrlInBrowser;

        SettingsDrawerControl.SettingsSaved += OnSettingsSaved;
        SettingsDrawerControl.Closed += CloseSettings;
        _settingsWindow.SettingsSaved += OnSettingsSaved;
        _settingsWindow.ClosedRequested += CloseSettings;
        ShortcutsOverlayControl.Closed += CloseShortcuts;

        MirroringViewControl.SurfaceSizeChanged += (_, _) => SyncVideoHostBounds();
        MirroringViewControl.ExitAudioOnlyRequested += ToggleAudioOnly;

        _videoHost.Resized += (w, h) => _uxPlay.NotifyWindowResized(w, h);
        _videoHost.DragWindowRequested += () =>
        {
            ReleaseCapture();
            SendMessageW(_hwnd, 0x00A1 /*WM_NCLBUTTONDOWN*/, new IntPtr(2 /*HTCAPTION*/), IntPtr.Zero);
        };
        _videoHost.AppShortcutRequested += HandleShortcut;

        _appWindow.Changed += AppWindow_Changed;
        _appWindow.Closing += AppWindow_Closing;

        _sidebarOverlay.DisconnectRequested += DisconnectActiveSession;
        _sidebarOverlay.TogglePcControlRequested += TogglePcControl;
        _sidebarOverlay.ToggleAspectRequested += ToggleAspectMode;
        _sidebarOverlay.ToggleMiniModeRequested += ToggleMiniMode;
        _sidebarOverlay.ToggleFullscreenRequested += ToggleFullscreen;
        _sidebarOverlay.ToggleAudioOnlyRequested += ToggleAudioOnly;
        _sidebarOverlay.OpenSettingsRequested += OpenSettings;
        _sidebarOverlay.OpenShortcutsRequested += OpenShortcuts;
        _sidebarOverlay.ScreenshotRequested += () => _ = CaptureScreenshotAsync();
        _sidebarOverlay.ToggleMuteRequested += ToggleMute;
        _sidebarOverlay.VolumeChanged += OnVolumeChanged;

        _trayIcon.ShowRequested += () => DispatcherQueue.TryEnqueue(RestoreFromTray);
        _trayIcon.SettingsRequested += () => DispatcherQueue.TryEnqueue(() =>
        {
            RestoreFromTray();
            OpenSettings();
        });
        _trayIcon.QuitRequested += () => DispatcherQueue.TryEnqueue(ExitApplicationCleanly);

        _uxPlay.StateChanged += (state, device, detail) =>
        {
            App.WriteLog($"[STATE] {state} device='{device}' detail='{detail}'");
            DispatcherQueue.TryEnqueue(() => HandleEngineStateChanged(state, device, detail));
        };

        _uxPlay.LogMessage += (level, msg) =>
        {
            if (level <= 6) App.WriteLog($"[UXPLAY L{level}] {msg}");
        };

        _uxPlay.VideoFormatChanged += fmt =>
            DispatcherQueue.TryEnqueue(() =>
            {
                _inputMapper.UpdateStreamFormat(fmt.Width, fmt.Height, fmt.RotationDegrees, _settings.AspectFill);
                ApplyAutoFitAspectRatioIfEnabled();
                UpdateTitleBarSessionLabel();
                UpdateSidebarState();
            });

        _uxPlay.PinRequired += pin =>
            DispatcherQueue.TryEnqueue(() =>
            {
                RestoreFromTray();
                IdleViewControl.UpdateBroadcastInfo(_settings.BroadcastName, pin);
            });

        _bleHid.StateChanged += (state, detail) =>
            DispatcherQueue.TryEnqueue(() => IdleViewControl.UpdateBluetoothStatus(state, detail));

        NetworkChange.NetworkAddressChanged += (_, _) =>
            DispatcherQueue.TryEnqueue(RefreshNetworkBand);
    }

    private void AppWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        SaveCurrentWindowBounds();
        if (_settings.EnableSystemTray && !_isExplicitExit)
        {
            args.Cancel = true;
            HideToTray();
        }
    }

    private void AppWindow_Changed(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (sender.Presenter is OverlappedPresenter p && p.State == OverlappedPresenterState.Minimized)
        {
            ResetSidebarImmediate();
            _edgeHandle.HideImmediate();
            _sidebarAnimTimer.Stop();
            _videoHost.SetVisible(false);
            return;
        }

        if (_isMirroring && !_isSettingsOpen && !_isShortcutsOpen && !_isHiddenInTray && !_sidebarAnimTimer.IsEnabled)
        {
            _sidebarAnimTimer.Start();
        }

        if (args.DidPositionChange || args.DidSizeChange || args.DidPresenterChange)
        {
            if (args.DidSizeChange || args.DidPresenterChange)
            {
                ApplyCustomTitleBar(visible: !_isFullscreen);
            }
            SyncVideoHostBounds();
            if (_sidebarOverlay.IsShown)
            {
                _sidebarOverlay.SetPresentation(_sidebarProgress, _videoHost.GetDpiScale(), GetTitleBarOffsetPx(), _isFullscreen, IsReducedMotion());
            }
        }
    }

    private async Task InitializeServicesAsync()
    {
        IdleViewControl.UpdateBroadcastInfo(_settings.BroadcastName, _settings.AirPlayPin);
        RefreshNetworkBand();
        _networkTimer.Start();

        _uxPlay.SetWindowHandle(_videoHost.Handle);
        if (!_uxPlay.Start(_settings))
        {
            IdleViewControl.UpdateConnectionStatus("Engine Error", "Verify GStreamer runtime and Bonjour/mDNS availability.");
        }

        if (_settings.AutoCheckUpdates)
        {
            var update = await UpdateCheckService.CheckForUpdateAsync();
            DispatcherQueue.TryEnqueue(() => IdleViewControl.SetUpdateAvailable(update));
        }

        await _bleHid.StartAsync();
    }

    private void RefreshNetworkBand()
    {
        var band = NetworkBandService.ProbeActiveNetwork();
        IdleViewControl.UpdateNetworkBand(band);
    }

    private void HandleEngineStateChanged(UxPlayNative.BcConnectionState state, string device, string detail)
    {
        switch (state)
        {
            case UxPlayNative.BcConnectionState.Idle:
                ExitMirroringUi();
                IdleViewControl.UpdateConnectionStatus(
                    "Ready to Connect",
                    "On your iPhone or iPad, open Control Center → Screen Mirroring and select this PC. No iOS app required.");
                IdleViewControl.UpdateBroadcastInfo(_settings.BroadcastName, _settings.AirPlayPin);
                _trayIcon.UpdateTooltip($"BlankCast ({_settings.BroadcastName}) · Ready");
                break;

            case UxPlayNative.BcConnectionState.Connecting:
                IdleViewControl.UpdateConnectionStatus(
                    $"Connecting {(string.IsNullOrWhiteSpace(device) ? "iPhone" : device)}...",
                    detail);
                _trayIcon.UpdateTooltip("BlankCast · Connecting...");
                break;

            case UxPlayNative.BcConnectionState.Mirroring:
                _hasVideoStream = true;
                _isAudioOnly = false;
                RestoreFromTray();
                EnterMirroringUi();
                MirroringViewControl.SetAudioOnlyMode(false, device, true, _settings.BroadcastName);
                ApplyAutoFitAspectRatioIfEnabled();
                SyncVideoHostBounds();
                UpdateTitleBarSessionLabel();
                UpdateSidebarState();
                _trayIcon.UpdateTooltip($"BlankCast · Mirroring {(string.IsNullOrWhiteSpace(device) ? "iPhone" : device)}");
                break;

            case UxPlayNative.BcConnectionState.AudioOnly:
                _isAudioOnly = true;
                RestoreFromTray();
                EnterMirroringUi();
                MirroringViewControl.SetAudioOnlyMode(true, device, _hasVideoStream, _settings.BroadcastName);
                SyncVideoHostBounds();
                UpdateTitleBarSessionLabel();
                UpdateSidebarState();
                _trayIcon.UpdateTooltip($"BlankCast · Audio from {(string.IsNullOrWhiteSpace(device) ? "iPhone" : device)}");
                break;

            case UxPlayNative.BcConnectionState.Error:
                ExitMirroringUi();
                IdleViewControl.UpdateConnectionStatus("Receiver Error", detail);
                _trayIcon.UpdateTooltip("BlankCast · Receiver Error");
                break;
        }
    }

    private void EnterMirroringUi()
    {
        if (!_isMirroring)
        {
            _isMirroring = true;
            _savedNormalBounds = new RectInt32(
                _appWindow.Position.X,
                _appWindow.Position.Y,
                _appWindow.Size.Width,
                _appWindow.Size.Height);

            ApplyCustomTitleBar(visible: !_isFullscreen);
            IdleViewControl.Visibility = Visibility.Collapsed;
            MirroringViewControl.Visibility = Visibility.Visible;
        }

        _lastMouseMoveTicks = Environment.TickCount64;
        if (!_isSettingsOpen && !_isShortcutsOpen && !_isHiddenInTray && !_sidebarAnimTimer.IsEnabled)
        {
            _sidebarAnimTimer.Start();
        }

        UpdateTitleBarSessionLabel();
        SyncVideoHostBounds();
        _ = RefreshTelemetryTimerState();
    }

    private void ExitMirroringUi()
    {
        if (!_isMirroring) return;

        SaveCurrentWindowBounds();
        _isMirroring = false;
        _hasVideoStream = false;
        _isAudioOnly = false;
        _sidebarPinnedOpen = false;
        _isSettingsOpen = false;
        _settingsWindow.HideWindow();
        SettingsDrawerControl.Visibility = Visibility.Collapsed;
        _telemetryTimer.Stop();
        _sidebarAnimTimer.Stop();
        ResetSidebarImmediate();
        _edgeHandle.HideImmediate();
        _videoHost.SetVisible(false);

        if (_isFullscreen)
        {
            _isFullscreen = false;
            _appWindow.SetPresenter(AppWindowPresenterKind.Overlapped);
        }
        _isMiniMode = false;

        if (_appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = false;
        }
        _sidebarOverlay.SetAlwaysOnTop(false);
        _edgeHandle.SetAlwaysOnTop(false);
        _settingsWindow.SetAlwaysOnTop(false);

        ApplyCustomTitleBar(visible: true);
        UpdateTitleBarSessionLabel();

        MirroringViewControl.SetAudioOnlyMode(false, string.Empty, false, _settings.BroadcastName);
        MirroringViewControl.Visibility = Visibility.Collapsed;
        IdleViewControl.Visibility = Visibility.Visible;
        _appWindow.MoveAndResize(_savedNormalBounds);
        _inputMapper.ResetState();
    }

    private void HideToTray()
    {
        _isHiddenInTray = true;
        _isSettingsOpen = false;
        _settingsWindow.HideWindow();
        _sidebarAnimTimer.Stop();
        _telemetryTimer.Stop();
        ResetSidebarImmediate();
        _edgeHandle.HideImmediate();
        _videoHost.SetVisible(false);
        _appWindow.Hide();
        if (!_trayBalloonShown)
        {
            _trayBalloonShown = true;
            _trayIcon.ShowBalloon("BlankCast running in tray", "AirPlay receiver is listening cleanly in the background.");
        }
    }

    private void RestoreFromTray()
    {
        if (!_isHiddenInTray)
        {
            if (_appWindow.Presenter is OverlappedPresenter p && p.State == OverlappedPresenterState.Minimized)
            {
                Win32Native.ShowWindow(_hwnd, Win32Native.SW_RESTORE);
                Win32Native.SetForegroundWindow(_hwnd);
            }
            return;
        }

        _isHiddenInTray = false;
        _appWindow.Show();
        Win32Native.ShowWindow(_hwnd, Win32Native.SW_RESTORE);
        Win32Native.SetForegroundWindow(_hwnd);
        Activate();
        SyncVideoHostBounds();
        if (_isMirroring && !_isSettingsOpen && !_isShortcutsOpen && !_sidebarAnimTimer.IsEnabled)
        {
            _sidebarAnimTimer.Start();
        }
        _ = RefreshTelemetryTimerState();
    }

    private void ExitApplicationCleanly()
    {
        _isExplicitExit = true;
        SaveCurrentWindowBounds();
        Close();
    }

    private void ResetSidebarImmediate()
    {
        _sidebarPinnedOpen = false;
        _sidebarTargetOpen = false;
        _sidebarProgress = 0.0;
        _sidebarOutSinceTicks = 0;
        _sidebarOverlay.HideImmediate();
    }

    private bool IsReducedMotion() => !_uiSettings.AnimationsEnabled;

    private void SidebarAnimTimer_Tick(object? sender, object e)
    {
        if (!_isMirroring || _isSettingsOpen || _isShortcutsOpen || _isHiddenInTray)
        {
            ResetSidebarImmediate();
            _edgeHandle.HideImmediate();
            _sidebarAnimTimer.Stop();
            return;
        }

        if (!Win32Native.GetCursorPos(out var pt) || !Win32Native.GetWindowRect(_hwnd, out var winRect))
        {
            return;
        }

        long now = Environment.TickCount64;
        if (Math.Abs(pt.X - _lastCursorPos.X) > 2 || Math.Abs(pt.Y - _lastCursorPos.Y) > 2)
        {
            _lastCursorPos = pt;
            _lastMouseMoveTicks = now;
        }

        int winW = Math.Max(1, winRect.Right - winRect.Left);
        int winH = Math.Max(1, winRect.Bottom - winRect.Top);
        double scale = _videoHost.GetDpiScale();
        int topOffset = GetTitleBarOffsetPx();

        IntPtr underCursor = Win32Native.WindowFromPoint(pt);
        Win32Native.GetWindowThreadProcessId(underCursor, out uint pidUnderCursor);
        bool overBlankCast = (pidUnderCursor == _currentPid);

        var workArea = DisplayArea.GetFromWindowId(_appWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        int sidebarW = Math.Max(220, (int)Math.Round(SidebarOverlayWindow.SidebarWidthDips * scale));
        int gapPx = (int)Math.Round(SidebarOverlayWindow.DockGapDips * scale);
        var (_, plannedSide) = WindowGeometryHelper.ComputeSidebarBounds(
            new RectInt32(winRect.Left, winRect.Top, winW, winH),
            workArea,
            sidebarW,
            gapPx,
            topOffset,
            _isFullscreen);

        int triggerStrip = (int)Math.Round(34.0 * scale);
        int edgeSlack = (int)Math.Round(8.0 * scale);

        if (_sidebarPinnedOpen)
        {
            _sidebarTargetOpen = true;
        }
        else if (!_sidebarTargetOpen)
        {
            bool inRightStrip = pt.X >= winRect.Right - triggerStrip && pt.X <= winRect.Right + edgeSlack;
            bool inLeftStrip = (plannedSide == SidebarDockSide.OutsideLeft) &&
                               (pt.X >= winRect.Left - edgeSlack && pt.X <= winRect.Left + triggerStrip);
            bool inOpenTrigger = overBlankCast &&
                                 (inRightStrip || inLeftStrip) &&
                                 pt.Y >= winRect.Top && pt.Y <= winRect.Bottom;
            if (inOpenTrigger)
            {
                _sidebarTargetOpen = true;
                _sidebarOutSinceTicks = 0;
                UpdateSidebarState();
                RefreshTelemetryHud();
            }
        }
        else
        {
            var sb = _sidebarOverlay.CurrentBounds;
            bool inStayZone;
            if (_sidebarOverlay.CurrentDockSide == SidebarDockSide.OutsideRight)
            {
                int minY = Math.Min(winRect.Top, sb.Y) - edgeSlack;
                int maxY = Math.Max(winRect.Bottom, sb.Y + sb.Height) + edgeSlack;
                int minX = winRect.Right - (int)Math.Round(38.0 * scale);
                int maxX = sb.X + sb.Width + (int)Math.Round(12.0 * scale);
                inStayZone = pt.X >= minX && pt.X <= maxX && pt.Y >= minY && pt.Y <= maxY;
            }
            else if (_sidebarOverlay.CurrentDockSide == SidebarDockSide.OutsideLeft)
            {
                int minY = Math.Min(winRect.Top, sb.Y) - edgeSlack;
                int maxY = Math.Max(winRect.Bottom, sb.Y + sb.Height) + edgeSlack;
                int minX = sb.X - (int)Math.Round(12.0 * scale);
                int maxX = winRect.Left + (int)Math.Round(38.0 * scale);
                inStayZone = pt.X >= minX && pt.X <= maxX && pt.Y >= minY && pt.Y <= maxY;
            }
            else
            {
                int stayLeft = winRect.Right - sidebarW - (int)Math.Round(16.0 * scale);
                inStayZone = overBlankCast &&
                             pt.X >= stayLeft && pt.X <= winRect.Right + edgeSlack &&
                             pt.Y >= winRect.Top + topOffset && pt.Y <= winRect.Bottom;
            }

            if (inStayZone)
            {
                _sidebarOutSinceTicks = 0;
            }
            else
            {
                if (_sidebarOutSinceTicks == 0)
                {
                    _sidebarOutSinceTicks = now;
                }
                else if (now - _sidebarOutSinceTicks >= 260)
                {
                    _sidebarTargetOpen = false;
                }
            }
        }

        bool reducedMotion = IsReducedMotion();
        double prev = _sidebarProgress;
        if (reducedMotion)
        {
            _sidebarProgress = _sidebarTargetOpen ? 1.0 : 0.0;
        }
        else if (_sidebarTargetOpen)
        {
            _sidebarProgress = Math.Min(1.0, _sidebarProgress + 0.14);
        }
        else
        {
            _sidebarProgress = Math.Max(0.0, _sidebarProgress - 0.12);
        }

        if (_sidebarProgress != prev || (_sidebarProgress > 0.005 && !_sidebarOverlay.IsShown))
        {
            _sidebarOverlay.SetPresentation(_sidebarProgress, scale, topOffset, _isFullscreen, reducedMotion);
            _ = RefreshTelemetryTimerState();
        }

        // Subtle right-edge discovery handle when sidebar is closed and mouse recently moved
        if (_sidebarProgress <= 0.02 && !_isAudioOnly)
        {
            long idleMs = now - _lastMouseMoveTicks;
            double handleOpacity = overBlankCast && idleMs < 4000
                ? (idleMs < 3000 ? 1.0 : Math.Max(0.0, 1.0 - ((idleMs - 3000) / 1000.0)))
                : 0.0;
            _edgeHandle.SetPresentation(handleOpacity, scale, topOffset);
        }
        else
        {
            _edgeHandle.HideImmediate();
        }
    }

    private void ToggleSidebarPinned()
    {
        if (!_isMirroring || _isSettingsOpen || _isShortcutsOpen) return;
        _sidebarPinnedOpen = !_sidebarPinnedOpen;
        _sidebarTargetOpen = _sidebarPinnedOpen;
        if (_sidebarPinnedOpen)
        {
            UpdateSidebarState();
            RefreshTelemetryHud();
        }
    }

    private bool RefreshTelemetryTimerState()
    {
        bool shouldRun = _isMirroring && _settings.ShowTelemetryHud && _sidebarOverlay.IsShown && !_isHiddenInTray;
        if (shouldRun && !_telemetryTimer.IsEnabled)
        {
            RefreshTelemetryHud();
            _telemetryTimer.Start();
        }
        else if (!shouldRun && _telemetryTimer.IsEnabled)
        {
            _telemetryTimer.Stop();
        }
        return shouldRun;
    }

    private void RefreshTelemetryHud()
    {
        if (!_settings.ShowTelemetryHud)
        {
            _sidebarOverlay.UpdateTelemetry(null, false);
            return;
        }
        _sidebarOverlay.UpdateTelemetry(_uxPlay.GetTelemetry(), true);
    }

    private void ApplyAutoFitAspectRatioIfEnabled()
    {
        if (!_settings.AutoFitAspectRatio || _settings.AspectFill || !_isMirroring || !_hasVideoStream || _isFullscreen || _isAudioOnly)
        {
            return;
        }

        var fmt = _uxPlay.CurrentVideoFormat;
        if (fmt.Width <= 0 || fmt.Height <= 0) return;

        var area = DisplayArea.GetFromWindowId(_appWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        var current = new RectInt32(
            _appWindow.Position.X,
            _appWindow.Position.Y,
            _appWindow.Size.Width,
            _appWindow.Size.Height);

        int bezelPx = IsCurvedMirroringActive() ? (int)Math.Round(2.0 * _videoHost.GetDpiScale()) : 0;
        var fitted = WindowGeometryHelper.ComputeFittedWindowBounds(
            current,
            area,
            fmt.Width,
            fmt.Height,
            GetTitleBarOffsetPx(),
            _isMiniMode,
            bezelPx);

        _appWindow.MoveAndResize(fitted);
        UpdateWindowCornerShape();
    }

    private void SaveCurrentWindowBounds()
    {
        if (_isFullscreen || _isHiddenInTray) return;
        if (_appWindow.Presenter is OverlappedPresenter p && p.State == OverlappedPresenterState.Minimized) return;

        var bounds = new RectInt32(
            _appWindow.Position.X,
            _appWindow.Position.Y,
            _appWindow.Size.Width,
            _appWindow.Size.Height);

        if (_isMiniMode)
        {
            _settings.MiniWindowX = bounds.X;
            _settings.MiniWindowY = bounds.Y;
            _settings.MiniWindowWidth = bounds.Width;
            _settings.MiniWindowHeight = bounds.Height;
        }
        else if (!_isMirroring)
        {
            _savedNormalBounds = bounds;
            _settings.WindowX = bounds.X;
            _settings.WindowY = bounds.Y;
            _settings.WindowWidth = bounds.Width;
            _settings.WindowHeight = bounds.Height;
        }

        _settingsStore.Save(_settings);
    }

    private void UpdateTitleBarSessionLabel()
    {
        if (!_isMirroring)
        {
            TitleBarSessionText.Text = string.Empty;
            TitleBarSessionText.Visibility = Visibility.Collapsed;
            return;
        }

        string dev = string.IsNullOrWhiteSpace(_uxPlay.ConnectedDeviceName) ? "iPhone" : _uxPlay.ConnectedDeviceName;
        string baseLabel;
        if (_hasVideoStream)
        {
            var fmt = _uxPlay.CurrentVideoFormat;
            baseLabel = $"·  {dev}  ·  {fmt.Width}×{fmt.Height}";
        }
        else
        {
            baseLabel = $"·  {dev}  ·  Audio-Only";
        }

        TitleBarSessionText.Text = string.IsNullOrEmpty(_statusToastText)
            ? baseLabel
            : $"{baseLabel}  ·  {_statusToastText}";
        TitleBarSessionText.Visibility = Visibility.Visible;
    }

    private int GetTitleBarOffsetPx()
    {
        if (CustomTitleBar.Visibility != Visibility.Visible) return 0;
        return (int)Math.Round(TitleBarRow.Height.Value * _videoHost.GetDpiScale());
    }

    private void SyncVideoHostBounds()
    {
        bool inWindowSettings = SettingsDrawerControl.Visibility == Visibility.Visible;
        if (!_isMirroring || _isAudioOnly || inWindowSettings || _isShortcutsOpen || _isHiddenInTray)
        {
            _videoHost.SetVisible(false);
            return;
        }

        if (!Win32Native.GetClientRect(_hwnd, out var cRect)) return;
        double scale = _videoHost.GetDpiScale();
        int clientW = Math.Max(1, cRect.Right - cRect.Left);
        int clientH = Math.Max(1, cRect.Bottom - cRect.Top);
        int topOffset = GetTitleBarOffsetPx();

        bool curved = IsCurvedMirroringActive();
        int bezelPx = curved ? (int)Math.Round(2.0 * scale) : 0;
        int x = bezelPx;
        int y = topOffset;
        int videoWidth = Math.Max(1, clientW - (bezelPx * 2));
        int videoHeight = Math.Max(1, clientH - topOffset - bezelPx);

        _videoHost.SetBounds(x, y, videoWidth, videoHeight, visible: true);
        UpdateWindowCornerShape();
        _uxPlay.SetWindowHandle(_videoHost.Handle);
        _uxPlay.NotifyWindowResized(videoWidth, videoHeight);
    }

    private void UpdateSidebarState()
    {
        string streamInfo;
        if (_hasVideoStream)
        {
            var fmt = _uxPlay.CurrentVideoFormat;
            string codec = fmt.Codec == UxPlayNative.BcVideoCodec.H265 ? "H.265" : "H.264";
            streamInfo = $"{codec} · {fmt.Width}×{fmt.Height}";
        }
        else
        {
            streamInfo = "AirPlay Audio";
        }

        _sidebarOverlay.UpdateState(
            _uxPlay.ConnectedDeviceName,
            streamInfo,
            _settings.PcControlEnabled,
            _settings.AspectFill,
            _isMiniMode,
            _isFullscreen,
            _isAudioOnly,
            _settings.AudioVolume,
            _settings.AudioMuted);
        RefreshTelemetryHud();
    }

    private void DisconnectActiveSession()
    {
        _uxPlay.DisconnectClient();
        ExitMirroringUi();
    }

    private void TogglePcControl()
    {
        _settings.PcControlEnabled = !_settings.PcControlEnabled;
        _inputMapper.Enabled = _settings.PcControlEnabled;
        if (!_settings.PcControlEnabled) _inputMapper.ResetState();
        _settingsStore.Save(_settings);
        UpdateSidebarState();
    }

    private void ToggleAspectMode()
    {
        _settings.AspectFill = !_settings.AspectFill;
        _uxPlay.SetAspectMode(_settings.AspectFill);
        var fmt = _uxPlay.CurrentVideoFormat;
        _inputMapper.UpdateStreamFormat(fmt.Width, fmt.Height, fmt.RotationDegrees, _settings.AspectFill);
        if (!_settings.AspectFill)
        {
            ApplyAutoFitAspectRatioIfEnabled();
        }
        _settingsStore.Save(_settings);
        UpdateSidebarState();
    }

    private void OnVolumeChanged(double volume01)
    {
        _settings.AudioVolume = Math.Clamp(volume01, 0.0, 1.0);
        if (_settings.AudioVolume > 0.01 && _settings.AudioMuted)
        {
            _settings.AudioMuted = false;
        }
        _uxPlay.SetVolume(_settings.AudioMuted ? 0.0 : _settings.AudioVolume);
        _settingsStore.Save(_settings);
        UpdateSidebarState();
    }

    private void ToggleMute()
    {
        _settings.AudioMuted = !_settings.AudioMuted;
        _uxPlay.SetVolume(_settings.AudioMuted ? 0.0 : _settings.AudioVolume);
        _settingsStore.Save(_settings);
        UpdateSidebarState();
    }

    private async Task CaptureScreenshotAsync()
    {
        if (!_isMirroring || !_hasVideoStream || _isAudioOnly) return;

        string picturesDir = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        if (string.IsNullOrWhiteSpace(picturesDir))
        {
            picturesDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        }
        string outDir = Path.Combine(picturesDir, "BlankCast");
        Directory.CreateDirectory(outDir);
        string filePath = Path.Combine(outDir, $"BlankCast_{DateTime.Now:yyyyMMdd_HHmmss}.png");

        int rc = await Task.Run(() => _uxPlay.SaveScreenshotPng(filePath));
        if (rc != 0 || !File.Exists(filePath))
        {
            _sidebarOverlay.SetScreenshotFeedback("Capture failed");
            await Task.Delay(2000);
            _sidebarOverlay.SetScreenshotFeedback(null);
            return;
        }

        try
        {
            StorageFile storageFile = await StorageFile.GetFileFromPathAsync(filePath);
            var pkg = new DataPackage();
            pkg.SetBitmap(Windows.Storage.Streams.RandomAccessStreamReference.CreateFromFile(storageFile));
            Clipboard.SetContent(pkg);
        }
        catch (Exception ex)
        {
            App.WriteLog($"[SCREENSHOT] Clipboard copy skipped: {ex.Message}");
        }

        _sidebarOverlay.SetScreenshotFeedback("Saved PNG!");
        _statusToastText = $"Saved {Path.GetFileName(filePath)}";
        UpdateTitleBarSessionLabel();

        await Task.Delay(2500);
        _statusToastText = null;
        UpdateTitleBarSessionLabel();
        _sidebarOverlay.SetScreenshotFeedback(null);
    }

    private void ToggleMiniMode()
    {
        if (!_isMirroring) return;

        if (_isFullscreen)
        {
            _isFullscreen = false;
            _appWindow.SetPresenter(AppWindowPresenterKind.Overlapped);
            ApplyCustomTitleBar(visible: true);
        }

        if (_isMiniMode)
        {
            _settings.MiniWindowX = _appWindow.Position.X;
            _settings.MiniWindowY = _appWindow.Position.Y;
            _settings.MiniWindowWidth = _appWindow.Size.Width;
            _settings.MiniWindowHeight = _appWindow.Size.Height;
            _settingsStore.Save(_settings);
        }

        _isMiniMode = !_isMiniMode;
        if (_appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = _isMiniMode;
        }
        _sidebarOverlay.SetAlwaysOnTop(_isMiniMode);
        _edgeHandle.SetAlwaysOnTop(_isMiniMode);
        _settingsWindow.SetAlwaysOnTop(_isMiniMode);

        if (_isMiniMode)
        {
            var area = DisplayArea.GetFromWindowId(_appWindow.Id, DisplayAreaFallback.Primary).WorkArea;
            if (_settings.MiniWindowX is not null && _settings.MiniWindowY is not null &&
                _settings.MiniWindowWidth is not null && _settings.MiniWindowHeight is not null)
            {
                var restored = WindowGeometryHelper.ValidateRestoredBounds(
                    _settings.MiniWindowX,
                    _settings.MiniWindowY,
                    _settings.MiniWindowWidth,
                    _settings.MiniWindowHeight,
                    area,
                    360,
                    740);
                _appWindow.MoveAndResize(restored);
            }
            else
            {
                int miniW = 360;
                int miniH = 740;
                _appWindow.MoveAndResize(new RectInt32(
                    area.X + area.Width - miniW - 24,
                    area.Y + area.Height - miniH - 24,
                    miniW,
                    miniH));
            }
            ApplyAutoFitAspectRatioIfEnabled();
        }
        else
        {
            _appWindow.MoveAndResize(_savedNormalBounds);
            ApplyAutoFitAspectRatioIfEnabled();
        }

        SyncVideoHostBounds();
        UpdateSidebarState();
        if (_sidebarOverlay.IsShown)
        {
            _sidebarOverlay.SetPresentation(_sidebarProgress, _videoHost.GetDpiScale(), GetTitleBarOffsetPx(), _isFullscreen, IsReducedMotion());
        }
    }

    private void ToggleFullscreen()
    {
        if (!_isMirroring) return;
        _isMiniMode = false;
        _isFullscreen = !_isFullscreen;

        _appWindow.SetPresenter(_isFullscreen
            ? AppWindowPresenterKind.FullScreen
            : AppWindowPresenterKind.Overlapped);

        ApplyCustomTitleBar(visible: !_isFullscreen);
        if (!_isFullscreen && _appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = false;
        }
        _sidebarOverlay.SetAlwaysOnTop(_isFullscreen);
        _edgeHandle.SetAlwaysOnTop(_isFullscreen);

        SyncVideoHostBounds();
        UpdateSidebarState();
        if (_sidebarOverlay.IsShown)
        {
            _sidebarOverlay.SetPresentation(_sidebarProgress, _videoHost.GetDpiScale(), GetTitleBarOffsetPx(), _isFullscreen, IsReducedMotion());
        }
    }

    private void ToggleAudioOnly()
    {
        if (!_isMirroring) return;
        if (_isAudioOnly && !_hasVideoStream) return;
        _isAudioOnly = !_isAudioOnly;
        _uxPlay.SetAudioOnly(_isAudioOnly);
        MirroringViewControl.SetAudioOnlyMode(_isAudioOnly, _uxPlay.ConnectedDeviceName, _hasVideoStream, _settings.BroadcastName);
        SyncVideoHostBounds();
        UpdateSidebarState();
    }

    private void OpenSettings()
    {
        _isShortcutsOpen = false;
        ShortcutsOverlayControl.Visibility = Visibility.Collapsed;
        _isSettingsOpen = true;
        _sidebarAnimTimer.Stop();
        ResetSidebarImmediate();
        _edgeHandle.HideImmediate();

        if (_isMirroring && !_isFullscreen && !_isAudioOnly)
        {
            SettingsDrawerControl.Visibility = Visibility.Collapsed;
            _settingsWindow.SetAlwaysOnTop(_isMiniMode);
            _settingsWindow.Open(_settings, _videoHost.GetDpiScale());
            SyncVideoHostBounds();
        }
        else
        {
            _settingsWindow.HideWindow();
            _videoHost.SetVisible(false);
            SettingsDrawerControl.SetStandaloneMode(false);
            SettingsDrawerControl.LoadFrom(_settings);
            SettingsDrawerControl.Visibility = Visibility.Visible;
        }
    }

    private void CloseSettings()
    {
        _isSettingsOpen = false;
        _settingsWindow.HideWindow();
        SettingsDrawerControl.Visibility = Visibility.Collapsed;
        SyncVideoHostBounds();
        if (_isMirroring && !_isShortcutsOpen && !_sidebarAnimTimer.IsEnabled)
        {
            _sidebarAnimTimer.Start();
        }
    }

    private void OpenShortcuts()
    {
        _isSettingsOpen = false;
        _settingsWindow.HideWindow();
        SettingsDrawerControl.Visibility = Visibility.Collapsed;
        _isShortcutsOpen = true;
        _sidebarAnimTimer.Stop();
        ResetSidebarImmediate();
        _edgeHandle.HideImmediate();
        _videoHost.SetVisible(false);
        ShortcutsOverlayControl.Visibility = Visibility.Visible;
    }

    private void CloseShortcuts()
    {
        _isShortcutsOpen = false;
        ShortcutsOverlayControl.Visibility = Visibility.Collapsed;
        SyncVideoHostBounds();
        if (_isMirroring && !_isSettingsOpen && !_sidebarAnimTimer.IsEnabled)
        {
            _sidebarAnimTimer.Start();
        }
    }

    private void OnSettingsSaved(AppSettings updated)
    {
        var previous = _settings;
        _settings = updated;
        _settingsStore.Save(_settings);

        _inputMapper.Enabled = _settings.PcControlEnabled;
        IdleViewControl.UpdateBroadcastInfo(_settings.BroadcastName, _settings.AirPlayPin);
        ApplySystemServices();
        _uxPlay.SetAudioOffsetMs(_settings.AudioOffsetMs);

        bool needsRestart =
            !string.Equals(previous.BroadcastName, _settings.BroadcastName, StringComparison.Ordinal) ||
            !string.Equals(previous.AirPlayPin, _settings.AirPlayPin, StringComparison.Ordinal) ||
            previous.Resolution != _settings.Resolution ||
            previous.TargetFps != _settings.TargetFps ||
            previous.DecoderPreference != _settings.DecoderPreference ||
            previous.LowLatencyMode != _settings.LowLatencyMode ||
            previous.EnableH265 != _settings.EnableH265;

        CloseSettings();

        if (needsRestart)
        {
            _uxPlay.Start(_settings);
        }
        else
        {
            ApplyAutoFitAspectRatioIfEnabled();
            UpdateSidebarState();
        }

        if (_settings.AutoCheckUpdates && !previous.AutoCheckUpdates)
        {
            _ = RefreshUpdateBannerAsync();
        }
        else if (!_settings.AutoCheckUpdates)
        {
            IdleViewControl.SetUpdateAvailable(null);
        }
    }

    private async Task RefreshUpdateBannerAsync()
    {
        var update = await UpdateCheckService.CheckForUpdateAsync();
        DispatcherQueue.TryEnqueue(() => IdleViewControl.SetUpdateAvailable(update));
    }

    private static void OpenUrlInBrowser(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            App.WriteLog($"[UPDATE] Could not open release URL: {ex.Message}");
        }
    }

    private void RootContainer_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (FocusManager.GetFocusedElement(Content?.XamlRoot) is TextBox)
        {
            if (e.Key == VirtualKey.Escape && _isSettingsOpen)
            {
                CloseSettings();
                e.Handled = true;
            }
            return;
        }

        bool ctrl = (Win32Native.GetKeyState(0x11 /*VK_CONTROL*/) & 0x8000) != 0;
        bool alt = (Win32Native.GetKeyState(0x12 /*VK_MENU*/) & 0x8000) != 0;
        bool shift = (Win32Native.GetKeyState(0x10 /*VK_SHIFT*/) & 0x8000) != 0;

        if (HandleShortcut((int)e.Key, ctrl, alt, shift))
        {
            e.Handled = true;
        }
    }

    private bool HandleShortcut(int vk, bool ctrl, bool alt, bool shift)
    {
        const int VkF1 = 0x70;
        const int VkF11 = 0x7A;
        const int VkEscape = 0x1B;
        const int VkComma = 0xBC;
        const int VkSlash = 0xBF;
        const int VkA = 0x41;
        const int VkD = 0x44;
        const int VkM = 0x4D;
        const int VkP = 0x50;
        const int VkS = 0x53;
        const int VkT = 0x54;

        if (vk == VkEscape)
        {
            if (_isShortcutsOpen) { CloseShortcuts(); return true; }
            if (_isSettingsOpen) { CloseSettings(); return true; }
            if (_sidebarPinnedOpen) { _sidebarPinnedOpen = false; _sidebarTargetOpen = false; return true; }
            if (_isFullscreen) { ToggleFullscreen(); return true; }
            return false;
        }

        if (vk == VkF11)
        {
            ToggleFullscreen();
            return true;
        }

        if (vk == VkF1 || (vk == VkSlash && shift && !ctrl && !alt))
        {
            if (_isShortcutsOpen) CloseShortcuts(); else OpenShortcuts();
            return true;
        }

        if (alt && !ctrl && vk == VkT)
        {
            ToggleMiniMode();
            return true;
        }

        if (alt && !ctrl && vk == VkS)
        {
            ToggleSidebarPinned();
            return true;
        }

        if (ctrl && !alt && vk == VkComma)
        {
            if (_isSettingsOpen) CloseSettings(); else OpenSettings();
            return true;
        }

        if (ctrl && !alt && vk == VkS && _isMirroring)
        {
            _ = CaptureScreenshotAsync();
            return true;
        }

        if (ctrl && !alt && vk == VkD && _isMirroring)
        {
            DisconnectActiveSession();
            return true;
        }

        if (ctrl && !alt && vk == VkP && _isMirroring)
        {
            TogglePcControl();
            return true;
        }

        if (ctrl && !alt && vk == VkA && _isMirroring)
        {
            ToggleAspectMode();
            return true;
        }

        if (_isMirroring && ((ctrl && !alt && vk == VkM) || (!ctrl && !alt && !shift && vk == VkM && !_settings.PcControlEnabled)))
        {
            ToggleMute();
            return true;
        }

        return false;
    }

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    private void MainWindow_Closed(object sender, WindowEventArgs args)
    {
        SaveCurrentWindowBounds();
        _networkTimer.Stop();
        _sidebarAnimTimer.Stop();
        _telemetryTimer.Stop();
        _edgeHandle.Close();
        _sidebarOverlay.Close();
        _settingsWindow.Close();
        _trayIcon.Dispose();
        _uxPlay.Dispose();
        _bleHid.Dispose();
        _videoHost.Dispose();
    }
}
