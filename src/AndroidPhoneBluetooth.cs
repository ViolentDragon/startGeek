using System;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Qige
{
    internal static class AndroidPhoneBluetooth
    {
        private const string NetworkClass = @"SYSTEM\CurrentControlSet\Control\Network\{4D36E972-E325-11CE-BFC1-08002BE10318}\";

        internal static string Gateway()
        {
            string found = null;
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (adapter.OperationalStatus != OperationalStatus.Up || !IsBluetooth(adapter)) continue;
                try
                {
                    var properties = adapter.GetIPProperties();
                    var ipv4 = properties.GetIPv4Properties();
                    if (ipv4 == null) continue;
                    foreach (var gateway in properties.GatewayAddresses)
                    {
                        var ip = gateway.Address;
                        if (ip.AddressFamily != AddressFamily.InterNetwork || ip.Equals(IPAddress.Any)) continue;
                        uint index;
                        if (GetBestInterface(BitConverter.ToUInt32(ip.GetAddressBytes(), 0), out index) != 0 || index != ipv4.Index) continue;
                        string candidate = ip.ToString();
                        if (found != null && candidate != found)
                            throw new IOException("当前有多个蓝牙网络，请只保留要投屏手机的个人区域网后重试。");
                        found = candidate;
                    }
                }
                catch (NetworkInformationException) { } // Adapter disconnected while enumerating.
            }
            if (found != null) return found;
            throw new IOException("未找到通往手机的蓝牙网络。请开启手机的「蓝牙网络共享」，在 Windows 蓝牙设置中加入该手机的个人区域网（接入点）。");
        }

        private static bool IsBluetooth(NetworkInterface adapter)
        {
            string path = @"HKEY_LOCAL_MACHINE\" + NetworkClass + adapter.Id + @"\Connection";
            string pnp = null;
            try { pnp = Registry.GetValue(path, "PnpInstanceID", "") as string; }
            catch (System.Security.SecurityException) { }
            catch (UnauthorizedAccessException) { }
            if (!string.IsNullOrEmpty(pnp) && pnp.StartsWith(@"BTH\MS_BTHPAN", StringComparison.OrdinalIgnoreCase)) return true;
            if (adapter.NetworkInterfaceType == NetworkInterfaceType.Wireless80211) return false;
            string description = adapter.Description.ToLowerInvariant();
            return (description.Contains("bluetooth") || description.Contains("蓝牙")) &&
                (description.Contains("personal area") || description.Contains("pan") || description.Contains("个人区域") || description.Contains("个人局域"));
        }

        internal static string Endpoint(string value, Func<string> gateway)
        {
            // Android displays the Wi-Fi IP even when the PC reaches its debugging service over PAN.
            string port = (value ?? "").Trim();
            if (port.Contains(":"))
            {
                string full = AndroidPhoneSession.Endpoint(port);
                port = full.Substring(full.LastIndexOf(':') + 1);
            }
            ushort number;
            if (!ushort.TryParse(port, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out number) || number == 0)
                throw new ArgumentException("请输入手机显示的端口，或粘贴完整的 IP 和端口。");
            return AndroidPhoneSession.Endpoint(gateway() + ":" + port);
        }

        [DllImport("iphlpapi.dll")]
        private static extern uint GetBestInterface(uint destination, out uint index);
    }
}
