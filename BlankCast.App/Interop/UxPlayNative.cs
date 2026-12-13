using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace BlankCast.App.Interop;

public static partial class UxPlayNative
{
    public const uint AbiVersion = 1;
    private const string DllName = "uxplay_core";

    private static bool _resolverRegistered;
    private static readonly object ResolverLock = new();

    public static void EnsureNativeLibrariesLoaded()
    {
        lock (ResolverLock)
        {
            if (_resolverRegistered) return;

            string baseDir = AppContext.BaseDirectory;
            string nativeDir = Path.Combine(baseDir, "native");
            if (Directory.Exists(nativeDir))
            {
                Win32Native.SetDllDirectoryW(nativeDir);
                Environment.SetEnvironmentVariable("GST_PLUGIN_PATH", Path.Combine(nativeDir, "gstreamer-1.0"));
            }

            NativeLibrary.SetDllImportResolver(typeof(UxPlayNative).Assembly, ResolveNativeLibrary);
            _resolverRegistered = true;
        }
    }

    private static IntPtr ResolveNativeLibrary(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (string.Equals(libraryName, DllName, StringComparison.OrdinalIgnoreCase))
        {
            string nativeDll = Path.Combine(AppContext.BaseDirectory, "native", "uxplay_core.dll");
            if (File.Exists(nativeDll) && NativeLibrary.TryLoad(nativeDll, out IntPtr handle))
            {
                return handle;
            }
        }
        return IntPtr.Zero;
    }

    public enum BcConnectionState : int
    {
        Stopped = 0,
        Idle = 1,
        Connecting = 2,
        Mirroring = 3,
        AudioOnly = 4,
        Error = 5
    }

    public enum BcDecoderPref : int
    {
        D3D11 = 0,
        D3D12 = 1,
        Auto = 2
    }

    public enum BcAspectMode : int
    {
        Fit = 0,
        Fill = 1
    }

    public enum BcVideoCodec : int
    {
        Unknown = 0,
        H264 = 1,
        H265 = 2
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct BcConfig
    {
        public uint AbiVersion;
        public IntPtr ServerName;
        public IntPtr PinCode;
        public int MaxWidth;
        public int MaxHeight;
        public int TargetFps;
        public BcDecoderPref DecoderPref;
        [MarshalAs(UnmanagedType.I1)]
        public bool LowLatencyMode;
        [MarshalAs(UnmanagedType.I1)]
        public bool H265Enabled;
        [MarshalAs(UnmanagedType.I1)]
        public bool AudioEnabled;
        public ushort RaopPort;
        public ushort AirplayPort;
        public nuint WindowHandle;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct BcVideoFormat
    {
        public int Width;
        public int Height;
        public int SourceWidth;
        public int SourceHeight;
        public int RotationDegrees;
        public BcVideoCodec Codec;
    }

    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct BcTelemetry
    {
        public ulong FramesReceived;
        public ulong FramesDroppedPruned;
        public ulong IdrRecoveryRequests;
        public uint CurrentQueueDepth;
        public double EstimatedFps;
        public fixed byte ActiveDecoder[64];
        public fixed byte ActiveAudioSink[64];
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void BcStateCallback(IntPtr userData, BcConnectionState state, IntPtr deviceNameUtf8, IntPtr detailUtf8);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void BcVideoFormatCallback(IntPtr userData, in BcVideoFormat format);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void BcPinCallback(IntPtr userData, IntPtr pinUtf8);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void BcLogCallback(IntPtr userData, int level, IntPtr messageUtf8);

    [StructLayout(LayoutKind.Sequential)]
    public struct BcCallbacks
    {
        public IntPtr UserData;
        public IntPtr OnStateChanged;
        public IntPtr OnVideoFormatChanged;
        public IntPtr OnPinRequired;
        public IntPtr OnLog;
    }

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr bc_engine_create(in BcConfig config, in BcCallbacks callbacks);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int bc_engine_start(IntPtr engine);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern void bc_engine_stop(IntPtr engine);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern void bc_engine_destroy(IntPtr engine);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern void bc_engine_set_window_handle(IntPtr engine, nuint hwnd);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern void bc_engine_set_aspect_mode(IntPtr engine, BcAspectMode mode);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern void bc_engine_set_audio_only(IntPtr engine, [MarshalAs(UnmanagedType.I1)] bool audioOnly);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern void bc_engine_set_volume(IntPtr engine, double volume0To1);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern void bc_engine_set_audio_offset_ms(IntPtr engine, int offsetMs);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int bc_engine_save_screenshot_png(IntPtr engine, IntPtr outputPathUtf8);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern void bc_engine_disconnect_client(IntPtr engine);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern void bc_engine_notify_window_resized(IntPtr engine, int width, int height);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int bc_engine_get_telemetry(IntPtr engine, out BcTelemetry telemetry);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int bc_probe_gstreamer_capabilities(IntPtr outJson, int capacity);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public static extern bool bc_nal_is_idr_frame(IntPtr data, int len, [MarshalAs(UnmanagedType.I1)] bool isH265);
}
