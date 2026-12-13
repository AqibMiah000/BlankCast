using System;
using System.Runtime.InteropServices;
using System.Text;
using BlankCast.App.Services;

namespace BlankCast.App.Interop;

public sealed record VideoFormatInfo(
    int Width,
    int Height,
    int SourceWidth,
    int SourceHeight,
    int RotationDegrees,
    UxPlayNative.BcVideoCodec Codec);

public sealed record TelemetrySnapshot(
    ulong FramesReceived,
    ulong FramesDroppedPruned,
    ulong IdrRecoveryRequests,
    uint CurrentQueueDepth,
    double EstimatedFps,
    string ActiveDecoder,
    string ActiveAudioSink);

public sealed class UxPlayService : IDisposable
{
    private readonly object _sync = new();
    private IntPtr _engine = IntPtr.Zero;
    private nuint _currentHwnd;

    // Pinned callback delegates for the lifetime of the native engine
    private UxPlayNative.BcStateCallback? _stateDelegate;
    private UxPlayNative.BcVideoFormatCallback? _formatDelegate;
    private UxPlayNative.BcPinCallback? _pinDelegate;
    private UxPlayNative.BcLogCallback? _logDelegate;

    public event Action<UxPlayNative.BcConnectionState, string, string>? StateChanged;
    public event Action<VideoFormatInfo>? VideoFormatChanged;
    public event Action<string>? PinRequired;
    public event Action<int, string>? LogMessage;

    public UxPlayNative.BcConnectionState CurrentState { get; private set; } = UxPlayNative.BcConnectionState.Stopped;
    public string ConnectedDeviceName { get; private set; } = string.Empty;
    public VideoFormatInfo CurrentVideoFormat { get; private set; } = new(1170, 2532, 1170, 2532, 0, UxPlayNative.BcVideoCodec.H264);

    public UxPlayService()
    {
        UxPlayNative.EnsureNativeLibrariesLoaded();
    }

    public bool Start(AppSettings settings)
    {
        lock (_sync)
        {
            StopInternal();

            _stateDelegate = OnNativeStateChanged;
            _formatDelegate = OnNativeVideoFormatChanged;
            _pinDelegate = OnNativePinRequired;
            _logDelegate = OnNativeLog;

            IntPtr namePtr = Marshal.StringToCoTaskMemUTF8(string.IsNullOrWhiteSpace(settings.BroadcastName) ? "BlankCast" : settings.BroadcastName.Trim());
            IntPtr pinPtr = string.IsNullOrWhiteSpace(settings.AirPlayPin)
                ? IntPtr.Zero
                : Marshal.StringToCoTaskMemUTF8(settings.AirPlayPin.Trim());

            try
            {
                (int maxW, int maxH) = settings.Resolution switch
                {
                    ResolutionPreset.Fhd1080p => (1920, 1080),
                    ResolutionPreset.Qhd1440p => (2560, 1440),
                    _ => (0, 0)
                };

                var cfg = new UxPlayNative.BcConfig
                {
                    AbiVersion = UxPlayNative.AbiVersion,
                    ServerName = namePtr,
                    PinCode = pinPtr,
                    MaxWidth = maxW,
                    MaxHeight = maxH,
                    TargetFps = settings.TargetFps == 30 ? 30 : 60,
                    DecoderPref = settings.DecoderPreference == DecoderBackend.D3D12
                        ? UxPlayNative.BcDecoderPref.D3D12
                        : UxPlayNative.BcDecoderPref.D3D11,
                    LowLatencyMode = settings.LowLatencyMode,
                    H265Enabled = settings.EnableH265,
                    AudioEnabled = true,
                    RaopPort = 0,
                    AirplayPort = 0,
                    WindowHandle = _currentHwnd
                };

                var cbs = new UxPlayNative.BcCallbacks
                {
                    UserData = IntPtr.Zero,
                    OnStateChanged = Marshal.GetFunctionPointerForDelegate(_stateDelegate),
                    OnVideoFormatChanged = Marshal.GetFunctionPointerForDelegate(_formatDelegate),
                    OnPinRequired = Marshal.GetFunctionPointerForDelegate(_pinDelegate),
                    OnLog = Marshal.GetFunctionPointerForDelegate(_logDelegate)
                };

                _engine = UxPlayNative.bc_engine_create(in cfg, in cbs);
                if (_engine == IntPtr.Zero)
                {
                    CurrentState = UxPlayNative.BcConnectionState.Error;
                    return false;
                }

                int rc = UxPlayNative.bc_engine_start(_engine);
                if (rc != 0)
                {
                    StopInternal();
                    CurrentState = UxPlayNative.BcConnectionState.Error;
                    return false;
                }

                UxPlayNative.bc_engine_set_volume(_engine, settings.AudioMuted ? 0.0 : settings.AudioVolume);
                UxPlayNative.bc_engine_set_audio_offset_ms(_engine, settings.AudioOffsetMs);
                return true;
            }
            finally
            {
                if (namePtr != IntPtr.Zero) Marshal.FreeCoTaskMem(namePtr);
                if (pinPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(pinPtr);
            }
        }
    }

    public void Stop()
    {
        lock (_sync)
        {
            StopInternal();
        }
    }

    private void StopInternal()
    {
        if (_engine != IntPtr.Zero)
        {
            UxPlayNative.bc_engine_stop(_engine);
            UxPlayNative.bc_engine_destroy(_engine);
            _engine = IntPtr.Zero;
        }
        CurrentState = UxPlayNative.BcConnectionState.Stopped;
        ConnectedDeviceName = string.Empty;
    }

    public void SetWindowHandle(IntPtr hwnd)
    {
        lock (_sync)
        {
            _currentHwnd = unchecked((nuint)hwnd.ToInt64());
            if (_engine != IntPtr.Zero)
            {
                UxPlayNative.bc_engine_set_window_handle(_engine, _currentHwnd);
            }
        }
    }

    public void NotifyWindowResized(int width, int height)
    {
        lock (_sync)
        {
            if (_engine != IntPtr.Zero)
            {
                UxPlayNative.bc_engine_notify_window_resized(_engine, width, height);
            }
        }
    }

    public void SetAspectMode(bool fill)
    {
        lock (_sync)
        {
            if (_engine != IntPtr.Zero)
            {
                UxPlayNative.bc_engine_set_aspect_mode(
                    _engine,
                    fill ? UxPlayNative.BcAspectMode.Fill : UxPlayNative.BcAspectMode.Fit);
            }
        }
    }

    public void SetAudioOnly(bool audioOnly)
    {
        lock (_sync)
        {
            if (_engine != IntPtr.Zero)
            {
                UxPlayNative.bc_engine_set_audio_only(_engine, audioOnly);
            }
        }
    }

    public void SetVolume(double volume0To1)
    {
        lock (_sync)
        {
            if (_engine != IntPtr.Zero)
            {
                UxPlayNative.bc_engine_set_volume(_engine, Math.Clamp(volume0To1, 0.0, 1.0));
            }
        }
    }

    public void SetAudioOffsetMs(int offsetMs)
    {
        lock (_sync)
        {
            if (_engine != IntPtr.Zero)
            {
                UxPlayNative.bc_engine_set_audio_offset_ms(_engine, Math.Clamp(offsetMs, -250, 250));
            }
        }
    }

    public int SaveScreenshotPng(string outputPath)
    {
        if (string.IsNullOrWhiteSpace(outputPath)) return -1;
        IntPtr pathPtr = Marshal.StringToCoTaskMemUTF8(outputPath);
        try
        {
            lock (_sync)
            {
                if (_engine == IntPtr.Zero) return -1;
                return UxPlayNative.bc_engine_save_screenshot_png(_engine, pathPtr);
            }
        }
        finally
        {
            Marshal.FreeCoTaskMem(pathPtr);
        }
    }

    public void DisconnectClient()
    {
        lock (_sync)
        {
            if (_engine != IntPtr.Zero)
            {
                UxPlayNative.bc_engine_disconnect_client(_engine);
            }
        }
    }

    public unsafe TelemetrySnapshot? GetTelemetry()
    {
        lock (_sync)
        {
            if (_engine == IntPtr.Zero) return null;
            if (UxPlayNative.bc_engine_get_telemetry(_engine, out var raw) != 0) return null;

            string dec = ReadFixedAscii(raw.ActiveDecoder, 64);
            string sink = ReadFixedAscii(raw.ActiveAudioSink, 64);
            return new TelemetrySnapshot(
                raw.FramesReceived,
                raw.FramesDroppedPruned,
                raw.IdrRecoveryRequests,
                raw.CurrentQueueDepth,
                raw.EstimatedFps,
                dec,
                sink);
        }
    }

    public string ProbeCapabilitiesJson()
    {
        IntPtr buf = Marshal.AllocHGlobal(1024);
        try
        {
            int rc = UxPlayNative.bc_probe_gstreamer_capabilities(buf, 1024);
            return rc == 0 ? (Marshal.PtrToStringUTF8(buf) ?? "{}") : "{}";
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    private static unsafe string ReadFixedAscii(byte* ptr, int maxLen)
    {
        int len = 0;
        while (len < maxLen && ptr[len] != 0) len++;
        return Encoding.UTF8.GetString(ptr, len);
    }

    private void OnNativeStateChanged(IntPtr userData, UxPlayNative.BcConnectionState state, IntPtr deviceNameUtf8, IntPtr detailUtf8)
    {
        string dev = Marshal.PtrToStringUTF8(deviceNameUtf8) ?? string.Empty;
        string detail = Marshal.PtrToStringUTF8(detailUtf8) ?? string.Empty;
        CurrentState = state;
        if (!string.IsNullOrEmpty(dev))
        {
            ConnectedDeviceName = dev;
        }
        else if (state == UxPlayNative.BcConnectionState.Idle || state == UxPlayNative.BcConnectionState.Stopped)
        {
            ConnectedDeviceName = string.Empty;
        }
        StateChanged?.Invoke(state, dev, detail);
    }

    private void OnNativeVideoFormatChanged(IntPtr userData, in UxPlayNative.BcVideoFormat format)
    {
        var info = new VideoFormatInfo(
            format.Width,
            format.Height,
            format.SourceWidth,
            format.SourceHeight,
            format.RotationDegrees,
            format.Codec);
        CurrentVideoFormat = info;
        VideoFormatChanged?.Invoke(info);
    }

    private void OnNativePinRequired(IntPtr userData, IntPtr pinUtf8)
    {
        string pin = Marshal.PtrToStringUTF8(pinUtf8) ?? string.Empty;
        PinRequired?.Invoke(pin);
    }

    private void OnNativeLog(IntPtr userData, int level, IntPtr messageUtf8)
    {
        string msg = Marshal.PtrToStringUTF8(messageUtf8) ?? string.Empty;
        LogMessage?.Invoke(level, msg);
    }

    public void Dispose()
    {
        Stop();
    }
}
