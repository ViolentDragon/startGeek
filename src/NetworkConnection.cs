using System;
using System.Collections;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Qige
{
    internal sealed class NetworkConnection
    {
        internal string Title,Address,Rate;

        // Use the same adapter for the SSID, link speed and IP address, even with several active links.
        internal static NetworkConnection Read()
        {
            var api=Type.GetType("Windows.Networking.Connectivity.NetworkInformation, Windows, ContentType=WindowsRuntime");
            object preferred=null;
            Guid id=Guid.Empty;
            try
            {
                if(api!=null) preferred=api.GetMethod("GetInternetConnectionProfile").Invoke(null,null);
                if(preferred!=null) id=AdapterId(preferred);
            }
            catch(Exception) { } // Connection profiles can disappear during a handoff.
            var link=NetworkInterface.GetAllNetworkInterfaces()
                .Where(n=>n.OperationalStatus==OperationalStatus.Up && n.NetworkInterfaceType!=NetworkInterfaceType.Loopback &&
                    n.NetworkInterfaceType!=NetworkInterfaceType.Tunnel)
                .Select(n=>new { Device=n,Properties=n.GetIPProperties(),Preferred=Matches(n.Id,id) })
                .OrderByDescending(n=>n.Preferred).ThenByDescending(n=>n.Properties.GatewayAddresses.Count>0)
                .ThenByDescending(n=>n.Device.NetworkInterfaceType==NetworkInterfaceType.Wireless80211).FirstOrDefault();
            if(link==null) return null;
            var device=link.Device;
            string ssid=null;
            if(device.NetworkInterfaceType==NetworkInterfaceType.Wireless80211 && api!=null)
            {
                try
                {
                    var profile=link.Preferred ? preferred :
                        ((IEnumerable)api.GetMethod("GetConnectionProfiles").Invoke(null,null)).Cast<object>()
                            .FirstOrDefault(p=>Matches(device.Id,AdapterId(p)) && Property(p,"WlanConnectionProfileDetails")!=null &&
                                p.GetType().GetMethod("GetNetworkConnectivityLevel").Invoke(p,null).ToString()!="None");
                    if(profile!=null)
                    {
                        var wlan=Property(profile,"WlanConnectionProfileDetails");
                        if(wlan!=null) ssid=(string)wlan.GetType().GetMethod("GetConnectedSsid").Invoke(wlan,null);
                    }
                }
                catch(Exception) { } // Keep the link type visible if Windows withholds the network name.
            }
            var ip=link.Properties.UnicastAddresses.FirstOrDefault(a=>a.Address.AddressFamily==AddressFamily.InterNetwork);
            return Describe(device.NetworkInterfaceType,ssid,device.Name,device.Speed,ip==null ? null : ip.Address.ToString());
        }

        private static object Property(object value,string name) { return value.GetType().GetProperty(name).GetValue(value); }
        private static Guid AdapterId(object profile)
        {
            var adapter=Property(profile,"NetworkAdapter");
            return adapter==null ? Guid.Empty : (Guid)Property(adapter,"NetworkAdapterId");
        }
        private static bool Matches(string name,Guid id)
        {
            Guid adapter;
            return id!=Guid.Empty && Guid.TryParse(name,out adapter) && adapter==id;
        }

        internal static NetworkConnection Describe(NetworkInterfaceType type,string ssid,string name,long speed,string address)
        {
            string title;
            switch(type)
            {
                case NetworkInterfaceType.Wireless80211:
                    title="Wi-Fi  ·  "+(String.IsNullOrEmpty(ssid) ? "暂时无法读取名称" : WifiNetwork.DisplayName(ssid));
                    break;
                case NetworkInterfaceType.Ethernet:
                case NetworkInterfaceType.Ethernet3Megabit:
                case NetworkInterfaceType.FastEthernetT:
                case NetworkInterfaceType.FastEthernetFx:
                case NetworkInterfaceType.GigabitEthernet: title="有线宽带  ·  "+name; break;
                case NetworkInterfaceType.Ppp: title="拨号宽带  ·  "+name; break;
                case NetworkInterfaceType.Wwanpp:
                case NetworkInterfaceType.Wwanpp2: title="移动网络  ·  "+name; break;
                default: title=name; break;
            }
            string rate=speed>0 ? (speed/1000000.0).ToString("0.#")+" Mbps" : null;
            return new NetworkConnection {Title=title,Address=address,Rate=rate};
        }
    }
}
