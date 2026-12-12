using System;
using System.Runtime.InteropServices;
using BlankCast.App.Interop;
using Xunit;

namespace BlankCast.Tests;

public sealed class NativeInteropTests
{
    [Fact]
    public void UxPlayCoreDll_LoadsCleanlyAndProbesCapabilities()
    {
        UxPlayNative.EnsureNativeLibrariesLoaded();

        IntPtr buf = Marshal.AllocHGlobal(1024);
        try
        {
            int rc = UxPlayNative.bc_probe_gstreamer_capabilities(buf, 1024);
            Assert.Equal(0, rc);
            string json = Marshal.PtrToStringUTF8(buf) ?? string.Empty;
            Assert.Contains("\"gst_init\":true", json);
            Assert.Contains("\"d3d11videosink\":true", json);
            Assert.Contains("\"wasapi2sink\":true", json);
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    [Fact]
    public void UxPlayCoreDll_DetectsIdrFramesViaPInvoke()
    {
        UxPlayNative.EnsureNativeLibrariesLoaded();

        byte[] idr = { 0x00, 0x00, 0x00, 0x01, 0x65, 0x88 };
        byte[] nonIdr = { 0x00, 0x00, 0x00, 0x01, 0x41, 0x9A };

        unsafe
        {
            fixed (byte* pIdr = idr)
            fixed (byte* pNonIdr = nonIdr)
            {
                Assert.True(UxPlayNative.bc_nal_is_idr_frame((IntPtr)pIdr, idr.Length, false));
                Assert.False(UxPlayNative.bc_nal_is_idr_frame((IntPtr)pNonIdr, nonIdr.Length, false));
            }
        }
    }
}
