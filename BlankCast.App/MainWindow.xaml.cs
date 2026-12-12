using System;
using System.Diagnostics;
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
using Microsoft.UI.Xaml.Input;
using Windows.Graphics;
using Windows.System;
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

    private readonly DispatcherTimer _sidebarAnimTimer;
    private readonly DispatcherTimer _networkTimer;

    private bool _isMirroring;
    private bool _hasVideoStream;
    private bool _isAudioOnly;
    private bool _isFullscreen;
    private bool _isMiniMode;
    private bool _isSettingsOpen;

    private bool _sidebarTargetOpen;
    private double _sidebarProgress;
    private long _sidebarOutSinceTicks;

    private RectInt32 _savedNormalBounds = new(160, 100, 1060, 700);

    public MainWindow()
    {
        InitializeComponent();

        _hwnd = WindowNative.GetWindowHandle(this);
        _currentPid = (uint)Environment.ProcessId;
        var windowId = Win32Interop.GetWindowIdFromWindow(_hwnd);
        _appWindow = AppWindow.GetFromWindowId(windowId);

        _settings = _settingsStore.Load();
        _inputMapper = new ViewportInputMapper(_bleHid) { Enabled = _settings.PcControlEnabled };
        _videoHost = new NativeVideoHost(_hwnd, _inputMapper);
        _sidebarOverlay = new SidebarOverlayWindow(_hwnd);

        _sidebarAnimTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _sidebarAnimTimer.Tick += SidebarAnimTimer_Tick;

        _networkTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _networkTimer.Tick += (_, _) => RefreshNetworkBand();

        ConfigureWindowChrome();
        WireEvents();

        Closed += MainWindow_Closed;
        _ = InitializeServicesAsync();
    }

    private void ConfigureWindowChrome()
    {
        _appWindow.Resize(new SizeInt32(1060, 700));
        ApplyCustomTitleBar(visible: true);
    }

    private void ApplyCustomTitleBar(bool visible)
    {
        if (visible)
        {
            TitleBarRow.Height = new GridLength(32);
            CustomTitleBar.Visibility = Visibility.Visible;
            ExtendsContentIntoTitleBar = true;
            SetTitleBar(CustomTitleBar);

            if (_appWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.SetBorderAndTitleBar(true, true);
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
        }
        else
        {
            TitleBarRow.Height = new GridLength(0);
            CustomTitleBar.Visibility = Visibility.Collapsed;
            ExtendsContentIntoTitleBar = false;
        }
    }

    private void WireEvents()
    {
        IdleViewControl.SettingsRequested += OpenSettings;
        IdleViewControl.RetryBluetoothRequested += () => _ = _bleHid.StartAsync();

        SettingsDrawerControl.SettingsSaved += OnSettingsSaved;
        SettingsDrawerControl.Closed += CloseSettings;

        MirroringViewControl.SurfaceSizeChanged += (_, _) => SyncVideoHostBounds();
        MirroringViewControl.ExitAudioOnlyRequested += ToggleAudioOnly;

        _videoHost.Resized += (w, h) => _uxPlay.NotifyWindowResized(w, h);
        _videoHost.DragWindowRequested += () =>
        {
            ReleaseCapture();
            SendMessageW(_hwnd, 0x00A1 /*WM_NCLBUTTONDOWN*/, new IntPtr(2 /*HTCAPTION*/), IntPtr.Zero);
        };

        _appWindow.Changed += AppWindow_Changed;

        _sidebarOverlay.DisconnectRequested += DisconnectActiveSession;
        _sidebarOverlay.TogglePcControlRequested += TogglePcControl;
        _sidebarOverlay.ToggleAspectRequested += ToggleAspectMode;
        _sidebarOverlay.ToggleMiniModeRequested += ToggleMiniMode;
        _sidebarOverlay.ToggleFullscreenRequested += ToggleFullscreen;
        _sidebarOverlay.ToggleAudioOnlyRequested += ToggleAudioOnly;
        _sidebarOverlay.OpenSettingsRequested += OpenSettings;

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
                UpdateTitleBarSessionLabel();
                UpdateSidebarState();
            });

        _uxPlay.PinRequired += pin =>
            DispatcherQueue.TryEnqueue(() => IdleViewControl.UpdateBroadcastInfo(_settings.BroadcastName, pin));

        _bleHid.StateChanged += (state, detail) =>
            DispatcherQueue.TryEnqueue(() => IdleViewControl.UpdateBluetoothStatus(state, detail));

        NetworkChange.NetworkAddressChanged += (_, _) =>
            DispatcherQueue.TryEnqueue(RefreshNetworkBand);
    }

    private void AppWindow_Changed(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (sender.Presenter is OverlappedPresenter p && p.State == OverlappedPresenterState.Minimized)
        {
            ResetSidebarImmediate();
            _sidebarAnimTimer.Stop();
            _videoHost.SetVisible(false);
            return;
        }

        if (_isMirroring && !_isSettingsOpen && !_sidebarAnimTimer.IsEnabled)
        {
            _sidebarAnimTimer.Start();
        }

        if (args.DidPositionChange || args.DidSizeChange || args.DidPresenterChange)
        {
            SyncVideoHostBounds();
            if (_sidebarOverlay.IsShown)
            {
                _sidebarOverlay.SetPresentation(_sidebarProgress, _videoHost.GetDpiScale(), GetTitleBarOffsetPx());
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
                break;

            case UxPlayNative.BcConnectionState.Connecting:
                IdleViewControl.UpdateConnectionStatus(
                    $"Connecting {(string.IsNullOrWhiteSpace(device) ? "iPhone" : device)}...",
                    detail);
                break;

            case UxPlayNative.BcConnectionState.Mirroring:
                _hasVideoStream = true;
                _isAudioOnly = false;
                EnterMirroringUi();
                MirroringViewControl.SetAudioOnlyMode(false, device, true, _settings.BroadcastName);
                SyncVideoHostBounds();
                UpdateTitleBarSessionLabel();
                UpdateSidebarState();
                break;

            case UxPlayNative.BcConnectionState.AudioOnly:
                _isAudioOnly = true;
                EnterMirroringUi();
                MirroringViewControl.SetAudioOnlyMode(true, device, _hasVideoStream, _settings.BroadcastName);
                SyncVideoHostBounds();
                UpdateTitleBarSessionLabel();
                UpdateSidebarState();
                break;

            case UxPlayNative.BcConnectionState.Error:
                ExitMirroringUi();
                IdleViewControl.UpdateConnectionStatus("Receiver Error", detail);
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

        if (!_isSettingsOpen && !_sidebarAnimTimer.IsEnabled)
        {
            _sidebarAnimTimer.Start();
        }

        UpdateTitleBarSessionLabel();
        SyncVideoHostBounds();
    }

    private void ExitMirroringUi()
    {
        if (!_isMirroring) return;

        _isMirroring = false;
        _hasVideoStream = false;
        _isAudioOnly = false;
        _sidebarAnimTimer.Stop();
        ResetSidebarImmediate();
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

        ApplyCustomTitleBar(visible: true);
        UpdateTitleBarSessionLabel();

        MirroringViewControl.SetAudioOnlyMode(false, string.Empty, false, _settings.BroadcastName);
        MirroringViewControl.Visibility = Visibility.Collapsed;
        IdleViewControl.Visibility = Visibility.Visible;
        _appWindow.MoveAndResize(_savedNormalBounds);
        _inputMapper.ResetState();
    }

    private void ResetSidebarImmediate()
    {
        _sidebarTargetOpen = false;
        _sidebarProgress = 0.0;
        _sidebarOutSinceTicks = 0;
        _sidebarOverlay.HideImmediate();
    }

    private void SidebarAnimTimer_Tick(object? sender, object e)
    {
        if (!_isMirroring || _isSettingsOpen)
        {
            ResetSidebarImmediate();
            _sidebarAnimTimer.Stop();
            return;
        }

        if (!Win32Native.GetCursorPos(out var pt) || !Win32Native.GetClientRect(_hwnd, out var clientRect))
        {
            return;
        }

        var origin = new Win32Native.POINT { X = 0, Y = 0 };
        if (!Win32Native.ClientToScreen(_hwnd, ref origin))
        {
            return;
        }

        int clientW = Math.Max(1, clientRect.Right - clientRect.Left);
        int clientH = Math.Max(1, clientRect.Bottom - clientRect.Top);
        double scale = _videoHost.GetDpiScale();
        int topOffset = GetTitleBarOffsetPx();

        IntPtr underCursor = Win32Native.WindowFromPoint(pt);
        Win32Native.GetWindowThreadProcessId(underCursor, out uint pidUnderCursor);
        bool overBlankCast = (pidUnderCursor == _currentPid);

        int openLeft = origin.X + clientW - (int)Math.Round(32.0 * scale);
        int stayLeft = origin.X + clientW - (int)Math.Round((SidebarOverlayWindow.SidebarWidthDips + 16.0) * scale);
        int rightEdge = origin.X + clientW + (int)Math.Round(6.0 * scale);
        int topEdge = origin.Y + topOffset;
        int bottomEdge = origin.Y + clientH;

        if (!_sidebarTargetOpen)
        {
            bool inOpenTrigger = overBlankCast &&
                                 pt.X >= openLeft && pt.X <= rightEdge &&
                                 pt.Y >= topEdge && pt.Y <= bottomEdge;
            if (inOpenTrigger)
            {
                _sidebarTargetOpen = true;
                _sidebarOutSinceTicks = 0;
                UpdateSidebarState();
            }
        }
        else
        {
            bool inStayZone = overBlankCast &&
                              pt.X >= stayLeft && pt.X <= rightEdge &&
                              pt.Y >= topEdge && pt.Y <= bottomEdge;
            if (inStayZone)
            {
                _sidebarOutSinceTicks = 0;
            }
            else
            {
                long now = Environment.TickCount64;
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

        double prev = _sidebarProgress;
        if (_sidebarTargetOpen)
        {
            _sidebarProgress = Math.Min(1.0, _sidebarProgress + 0.14);
        }
        else
        {
            _sidebarProgress = Math.Max(0.0, _sidebarProgress - 0.12);
        }

        if (_sidebarProgress != prev || (_sidebarProgress > 0.005 && !_sidebarOverlay.IsShown))
        {
            _sidebarOverlay.SetPresentation(_sidebarProgress, scale, topOffset);
        }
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
        if (_hasVideoStream)
        {
            var fmt = _uxPlay.CurrentVideoFormat;
            TitleBarSessionText.Text = $"·  {dev}  ·  {fmt.Width}×{fmt.Height}";
        }
        else
        {
            TitleBarSessionText.Text = $"·  {dev}  ·  Audio-Only";
        }
        TitleBarSessionText.Visibility = Visibility.Visible;
    }

    private int GetTitleBarOffsetPx()
    {
        if (CustomTitleBar.Visibility != Visibility.Visible) return 0;
        return (int)Math.Round(32 * _videoHost.GetDpiScale());
    }

    private void SyncVideoHostBounds()
    {
        if (!_isMirroring || _isAudioOnly || _isSettingsOpen)
        {
            _videoHost.SetVisible(false);
            return;
        }

        double scale = _videoHost.GetDpiScale();
        int clientW = Math.Max(1, (int)Math.Round(RootContainer.ActualWidth * scale));
        int clientH = Math.Max(1, (int)Math.Round(RootContainer.ActualHeight * scale));
        int topOffset = GetTitleBarOffsetPx();
        int videoHeight = Math.Max(1, clientH - topOffset);

        _videoHost.SetBounds(0, topOffset, clientW, videoHeight, visible: true);
        _uxPlay.SetWindowHandle(_videoHost.Handle);
        _uxPlay.NotifyWindowResized(clientW, videoHeight);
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
            _isAudioOnly);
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
        _settingsStore.Save(_settings);
        UpdateSidebarState();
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

        _isMiniMode = !_isMiniMode;
        if (_appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = _isMiniMode;
        }
        _sidebarOverlay.SetAlwaysOnTop(_isMiniMode);

        if (_isMiniMode)
        {
            var area = DisplayArea.GetFromWindowId(_appWindow.Id, DisplayAreaFallback.Primary).WorkArea;
            int miniW = 360;
            int miniH = 740;
            _appWindow.MoveAndResize(new RectInt32(
                area.X + area.Width - miniW - 24,
                area.Y + area.Height - miniH - 24,
                miniW,
                miniH));
        }
        else
        {
            _appWindow.MoveAndResize(_savedNormalBounds);
        }

        SyncVideoHostBounds();
        UpdateSidebarState();
        if (_sidebarOverlay.IsShown)
        {
            _sidebarOverlay.SetPresentation(_sidebarProgress, _videoHost.GetDpiScale(), GetTitleBarOffsetPx());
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

        SyncVideoHostBounds();
        UpdateSidebarState();
        if (_sidebarOverlay.IsShown)
        {
            _sidebarOverlay.SetPresentation(_sidebarProgress, _videoHost.GetDpiScale(), GetTitleBarOffsetPx());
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
        _isSettingsOpen = true;
        _sidebarAnimTimer.Stop();
        ResetSidebarImmediate();
        _videoHost.SetVisible(false);
        SettingsDrawerControl.LoadFrom(_settings);
        SettingsDrawerControl.Visibility = Visibility.Visible;
    }

    private void CloseSettings()
    {
        _isSettingsOpen = false;
        SettingsDrawerControl.Visibility = Visibility.Collapsed;
        SyncVideoHostBounds();
        if (_isMirroring && !_sidebarAnimTimer.IsEnabled)
        {
            _sidebarAnimTimer.Start();
        }
    }

    private void OnSettingsSaved(AppSettings updated)
    {
        _settings = updated;
        _settingsStore.Save(_settings);
        _inputMapper.Enabled = _settings.PcControlEnabled;
        IdleViewControl.UpdateBroadcastInfo(_settings.BroadcastName, _settings.AirPlayPin);
        CloseSettings();

        _uxPlay.Start(_settings);
    }

    private void RootContainer_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.F11)
        {
            ToggleFullscreen();
            e.Handled = true;
        }
        else if (e.Key == VirtualKey.T && (Win32Native.GetKeyState(0x12 /*VK_MENU*/) & 0x8000) != 0)
        {
            ToggleMiniMode();
            e.Handled = true;
        }
        else if ((int)e.Key == 188 /*VK_OEM_COMMA*/ && (Win32Native.GetKeyState(0x11 /*VK_CONTROL*/) & 0x8000) != 0)
        {
            if (_isSettingsOpen) CloseSettings(); else OpenSettings();
            e.Handled = true;
        }
        else if (e.Key == VirtualKey.Escape && _isSettingsOpen)
        {
            CloseSettings();
            e.Handled = true;
        }
    }

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    private void MainWindow_Closed(object sender, WindowEventArgs args)
    {
        _networkTimer.Stop();
        _sidebarAnimTimer.Stop();
        _sidebarOverlay.Close();
        _uxPlay.Dispose();
        _bleHid.Dispose();
        _videoHost.Dispose();
    }
}
