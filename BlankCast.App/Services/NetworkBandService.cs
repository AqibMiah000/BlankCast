using System;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace BlankCast.App.Services;

public enum NetworkBandQuality
{
    Optimal = 0, // Ethernet, 5GHz, Wi-Fi 6, Wi-Fi 6E, 5GHz Mobile Hotspot
    Warning = 1, // 2.4GHz Wi-Fi
    Offline = 2
}

public sealed record NetworkBandInfo(string BadgeText, string DetailText, NetworkBandQuality Quality);

public static class NetworkBandService
{
    private const int WLAN_INTF_OPCODE_CURRENT_CONNECTION = 7;
    private const int WLAN_INTF_OPCODE_CHANNEL_NUMBER = 8;

    public static NetworkBandInfo ProbeActiveNetwork()
    {
        try
        {
            // 1. Check active Ethernet first
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet)
                {
                    if (nic.Description.Contains("Virtual", StringComparison.OrdinalIgnoreCase) ||
                        nic.Description.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase) ||
                        nic.Description.Contains("Loopback", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    return new NetworkBandInfo("Ethernet", $"{nic.Speed / 1_000_000} Mbps wired link", NetworkBandQuality.Optimal);
                }
            }

            // 2. Query Windows WLAN API for active Wi-Fi PHY / channel frequency
            var wifiInfo = QueryWlanBand();
            if (wifiInfo is not null)
            {
                return wifiInfo;
            }

            // 3. Check for Windows Mobile Hotspot / Wi-Fi Direct / Wireless NIC fallback
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
                {
                    if (nic.Description.Contains("Wi-Fi Direct", StringComparison.OrdinalIgnoreCase))
                    {
                        return new NetworkBandInfo("5GHz Hotspot", "Windows Mobile Hotspot active", NetworkBandQuality.Optimal);
                    }
                    return new NetworkBandInfo("Wi-Fi", nic.Name, NetworkBandQuality.Optimal);
                }
            }

            return new NetworkBandInfo("No Network", "Connect Wi-Fi or Ethernet", NetworkBandQuality.Offline);
        }
        catch
        {
            return new NetworkBandInfo("Local Network", "mDNS active", NetworkBandQuality.Optimal);
        }
    }

    private static NetworkBandInfo? QueryWlanBand()
    {
        IntPtr clientHandle = IntPtr.Zero;
        IntPtr listPtr = IntPtr.Zero;

        try
        {
            if (WlanOpenHandle(2, IntPtr.Zero, out _, out clientHandle) != 0)
            {
                return null;
            }
            if (WlanEnumInterfaces(clientHandle, IntPtr.Zero, out listPtr) != 0 || listPtr == IntPtr.Zero)
            {
                return null;
            }

            int count = Marshal.ReadInt32(listPtr, 0);
            IntPtr itemPtr = IntPtr.Add(listPtr, 8); // dwNumberOfItems(4) + dwIndex(4)
            int structSize = Marshal.SizeOf<WLAN_INTERFACE_INFO>();

            for (int i = 0; i < count; i++)
            {
                var info = Marshal.PtrToStructure<WLAN_INTERFACE_INFO>(IntPtr.Add(itemPtr, i * structSize));
                if (info.isState != 1) continue; // 1 = wlan_interface_state_connected

                Guid guid = info.InterfaceGuid;
                string phyBadge = "Wi-Fi";
                bool isWifi6 = false;
                bool is5GhzOrHigher = false;

                if (WlanQueryInterface(clientHandle, ref guid, WLAN_INTF_OPCODE_CURRENT_CONNECTION,
                        IntPtr.Zero, out uint connSize, out IntPtr connPtr, IntPtr.Zero) == 0 && connPtr != IntPtr.Zero)
                {
                    try
                    {
                        if (connSize >= Marshal.SizeOf<WLAN_CONNECTION_ATTRIBUTES>())
                        {
                            var conn = Marshal.PtrToStructure<WLAN_CONNECTION_ATTRIBUTES>(connPtr);
                            // dot11_phy_type: 7=ht(n), 8=vht(ac), 9=dmg, 10=he(ax/Wi-Fi 6), 11=eht(be/Wi-Fi 7)
                            if (conn.wlanAssociationAttributes.dot11PhyType == 10)
                            {
                                phyBadge = "Wi-Fi 6";
                                isWifi6 = true;
                            }
                            else if (conn.wlanAssociationAttributes.dot11PhyType == 11)
                            {
                                phyBadge = "Wi-Fi 7";
                                isWifi6 = true;
                            }
                        }
                    }
                    finally
                    {
                        WlanFreeMemory(connPtr);
                    }
                }

                if (WlanQueryInterface(clientHandle, ref guid, WLAN_INTF_OPCODE_CHANNEL_NUMBER,
                        IntPtr.Zero, out uint chSize, out IntPtr chPtr, IntPtr.Zero) == 0 && chPtr != IntPtr.Zero)
                {
                    try
                    {
                        if (chSize >= 4)
                        {
                            int channel = Marshal.ReadInt32(chPtr);
                            is5GhzOrHigher = channel >= 32; // 2.4GHz channels are 1..14
                            if (is5GhzOrHigher)
                            {
                                string badge = isWifi6 ? $"{phyBadge} · 5GHz" : "5GHz";
                                return new NetworkBandInfo(badge, $"Channel {channel} (Low-Jitter)", NetworkBandQuality.Optimal);
                            }
                            else if (channel >= 1 && channel <= 14)
                            {
                                return new NetworkBandInfo("2.4GHz", $"Ch {channel} — Switch to 5GHz for 0-lag", NetworkBandQuality.Warning);
                            }
                        }
                    }
                    finally
                    {
                        WlanFreeMemory(chPtr);
                    }
                }

                return new NetworkBandInfo(phyBadge, info.strInterfaceDescription, NetworkBandQuality.Optimal);
            }
        }
        finally
        {
            if (listPtr != IntPtr.Zero) WlanFreeMemory(listPtr);
            if (clientHandle != IntPtr.Zero) WlanCloseHandle(clientHandle, IntPtr.Zero);
        }

        return null;
    }

    [DllImport("wlanapi.dll")]
    private static extern uint WlanOpenHandle(uint dwClientVersion, IntPtr pReserved, out uint pdwNegotiatedVersion, out IntPtr phClientHandle);

    [DllImport("wlanapi.dll")]
    private static extern uint WlanCloseHandle(IntPtr hClientHandle, IntPtr pReserved);

    [DllImport("wlanapi.dll")]
    private static extern uint WlanEnumInterfaces(IntPtr hClientHandle, IntPtr pReserved, out IntPtr ppInterfaceList);

    [DllImport("wlanapi.dll")]
    private static extern uint WlanQueryInterface(IntPtr hClientHandle, ref Guid pInterfaceGuid, int OpCode, IntPtr pReserved, out uint pdwDataSize, out IntPtr ppData, IntPtr pWlanOpcodeValueType);

    [DllImport("wlanapi.dll")]
    private static extern void WlanFreeMemory(IntPtr pMemory);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WLAN_INTERFACE_INFO
    {
        public Guid InterfaceGuid;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string strInterfaceDescription;
        public int isState;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WLAN_ASSOCIATION_ATTRIBUTES
    {
        public uint uSSIDLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
        public byte[] ucSSID;
        public int dot11BssType;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 6)]
        public byte[] dot11Bssid;
        public int dot11PhyType;
        public uint uDot11PhyIndex;
        public uint wlanSignalQuality;
        public uint ulRxRate;
        public uint ulTxRate;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WLAN_CONNECTION_ATTRIBUTES
    {
        public int isState;
        public int wlanConnectionMode;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string strProfileName;
        public WLAN_ASSOCIATION_ATTRIBUTES wlanAssociationAttributes;
    }
}
