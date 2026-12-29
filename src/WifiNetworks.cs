using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Qige
{
    internal sealed class WifiNetwork
    {
        internal Guid Adapter;
        internal byte[] Ssid;
        internal string Profile,CreatedProfile;
        internal int Auth,Cipher,Quality;
        internal bool Secure;
        public bool Connected { get; internal set; }
        public string Name { get; internal set; }
        internal string Hex { get { return BitConverter.ToString(Ssid).Replace("-",""); } }
        internal bool Saved { get { return !String.IsNullOrEmpty(Profile); } }
        internal bool NeedsKey { get { return Secure && !Saved; } }
        internal bool CanJoin { get { return Saved || (!Secure && Auth==1) || (Secure && (Auth==7 || Auth==9) && Cipher==4); } }
        public string Signal { get { return Quality>=75 ? "\uE701" : Quality>=50 ? "\uE874" : Quality>=25 ? "\uE873" : "\uE872"; } }
        public string Description
        {
            get
            {
                string security=!Secure ? "开放" : Auth==7 ? "WPA2" : Auth==9 ? "WPA3" : "已加密";
                return (Connected ? "已连接" : Saved ? "已保存" : security)+"  ·  "+Quality+"%";
            }
        }
        public string Indicator { get { return Connected ? "\uE73E" : Secure ? "\uE72E" : ""; } }
        public string AccessibleName { get { return Name+"，"+Description; } }

        internal static string DisplayName(string text)
        {
            return new string(text.Select(c=>Char.IsControl(c) || (c>=0x202a && c<=0x202e) ? '\uFFFD' : c).ToArray());
        }

        internal static string Decode(byte[] ssid)
        {
            try { return DisplayName(new UTF8Encoding(false,true).GetString(ssid)); }
            catch(DecoderFallbackException) { return DisplayName(Encoding.Default.GetString(ssid)); }
        }

        // New credentials go directly to Windows. Qige never writes an XML file or runs a shell command.
        internal string ProfileXml(string name,string password)
        {
            if(!CanJoin || Saved) throw new InvalidOperationException();
            string auth=Secure ? (Auth==9 ? "WPA3SAE" : "WPA2PSK") : "open";
            string key="";
            if(Secure)
            {
                bool hex=Auth==7 && password.Length==64 && password.All(Uri.IsHexDigit);
                if(!hex && (password.Length<8 || password.Length>63 || password.Any(Char.IsControl)))
                    throw new ArgumentException("请输入 8 至 63 位 Wi-Fi 密码。");
                key="<sharedKey><keyType>"+(hex ? "networkKey" : "passPhrase")+"</keyType><protected>false</protected>"+
                    "<keyMaterial>"+SecurityElement.Escape(password)+"</keyMaterial></sharedKey>";
            }
            return "<WLANProfile xmlns=\"http://www.microsoft.com/networking/WLAN/profile/v1\"><name>"+SecurityElement.Escape(name)+
                "</name><SSIDConfig><SSID><hex>"+Hex+"</hex></SSID></SSIDConfig><connectionType>ESS</connectionType>"+
                "<connectionMode>manual</connectionMode><MSM><security><authEncryption><authentication>"+auth+
                "</authentication><encryption>"+(Secure ? "AES" : "none")+"</encryption><useOneX>false</useOneX>"+
                "</authEncryption>"+key+"</security></MSM></WLANProfile>";
        }
    }

    // Native Wi-Fi preserves the raw SSID and interface GUID, independent of Windows display language.
    internal static class WifiNetworks
    {
        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
        private struct Adapter
        {
            internal Guid Id;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=256)] internal string Description;
            internal int State;
        }
        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
        private struct Available
        {
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=256)] internal string Profile;
            internal uint Length;
            [MarshalAs(UnmanagedType.ByValArray,SizeConst=32)] internal byte[] Ssid;
            internal int BssType,AccessPoints,Connectable,Reason,PhyCount;
            [MarshalAs(UnmanagedType.ByValArray,SizeConst=8)] internal int[] PhyTypes;
            internal int More,Quality,Secure,Auth,Cipher,Flags,Reserved;
        }
        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
        private struct Parameters
        {
            internal int Mode;
            [MarshalAs(UnmanagedType.LPWStr)] internal string Profile;
            internal IntPtr Ssid,Bssids;
            internal int BssType,Flags;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct Notification { internal int Source,Code; internal Guid Adapter; internal int Size; internal IntPtr Data; }
        private delegate void Notify(ref Notification data,IntPtr context);
        private const string Api="wlanapi.dll";
        [DllImport(Api)] private static extern uint WlanOpenHandle(int version,IntPtr reserved,out int negotiated,out IntPtr client);
        [DllImport(Api)] private static extern uint WlanCloseHandle(IntPtr client,IntPtr reserved);
        [DllImport(Api)] private static extern uint WlanEnumInterfaces(IntPtr client,IntPtr reserved,out IntPtr list);
        [DllImport(Api)] private static extern uint WlanGetAvailableNetworkList(IntPtr client,ref Guid id,int flags,IntPtr reserved,out IntPtr list);
        [DllImport(Api)] private static extern uint WlanScan(IntPtr client,ref Guid id,IntPtr ssid,IntPtr ie,IntPtr reserved);
        [DllImport(Api)] private static extern uint WlanRegisterNotification(IntPtr client,int source,bool ignoreDuplicates,
            Notify callback,IntPtr context,IntPtr reserved,out int previous);
        [DllImport(Api)] private static extern uint WlanConnect(IntPtr client,ref Guid id,ref Parameters parameters,IntPtr reserved);
        [DllImport(Api)] private static extern uint WlanDisconnect(IntPtr client,ref Guid id,IntPtr reserved);
        [DllImport(Api,CharSet=CharSet.Unicode,ExactSpelling=true)]
        private static extern uint WlanDeleteProfile(IntPtr client,ref Guid id,string profile,IntPtr reserved);
        [DllImport(Api,CharSet=CharSet.Unicode,ExactSpelling=true)]
        private static extern uint WlanSetProfile(IntPtr client,ref Guid id,uint flags,string xml,IntPtr security,
            bool overwrite,IntPtr reserved,out uint reason);
        [DllImport(Api)] private static extern void WlanFreeMemory(IntPtr memory);

        private static void Check(uint code)
        {
            if(code!=0) throw new Win32Exception(unchecked((int)code));
        }

        private static IntPtr Open()
        {
            IntPtr client;
            int version;
            Check(WlanOpenHandle(2,IntPtr.Zero,out version,out client));
            return client;
        }

        private static T[] Rows<T>(IntPtr list) where T:struct
        {
            try
            {
                var result=new T[Marshal.ReadInt32(list)];
                int size=Marshal.SizeOf(typeof(T));
                for(int i=0;i<result.Length;i++)
                    result[i]=(T)Marshal.PtrToStructure(IntPtr.Add(list,8+i*size),typeof(T));
                return result;
            }
            finally { WlanFreeMemory(list); }
        }

        private static IEnumerable<WifiNetwork> Read(IntPtr client,Guid id)
        {
            IntPtr list;
            Check(WlanGetAvailableNetworkList(client,ref id,0,IntPtr.Zero,out list));
            foreach(var row in Rows<Available>(list))
            {
                bool connected=(row.Flags & 1)!=0;
                if(row.Length==0 || row.Length>32 || row.BssType!=1 || (!connected && row.Connectable==0)) continue;
                var ssid=row.Ssid.Take((int)row.Length).ToArray();
                yield return new WifiNetwork { Adapter=id,Ssid=ssid,Name=WifiNetwork.Decode(ssid),
                    Profile=row.Profile,Connected=connected,Quality=Math.Min(100,Math.Max(0,row.Quality)),
                    Secure=row.Secure!=0,Auth=row.Auth,Cipher=row.Cipher };
            }
        }

        internal static WifiNetwork[] Sort(IEnumerable<WifiNetwork> networks)
        {
            return networks.OrderByDescending(n=>n.Connected).ThenByDescending(n=>n.Saved).ThenByDescending(n=>n.Quality)
                .GroupBy(n=>new { n.Hex,n.Auth,n.Cipher }).Select(g=>g.First())
                .OrderByDescending(n=>n.Connected).ThenByDescending(n=>n.Quality).ThenBy(n=>n.Name).ToArray();
        }

        internal static Task<WifiNetwork[]> Scan(CancellationToken token)
        {
            return Task.Run(()=>{
                var client=Open();
                try
                {
                    IntPtr list;
                    Check(WlanEnumInterfaces(client,IntPtr.Zero,out list));
                    var adapters=Rows<Adapter>(list);
                    if(adapters.Length==0) throw new InvalidOperationException("未检测到无线网卡。");
                    var result=new List<WifiNetwork>();
                    Win32Exception failure=null;
                    foreach(var adapter in adapters)
                    {
                        token.ThrowIfCancellationRequested();
                        try
                        {
                            Update(client,adapter.Id,token);
                            result.AddRange(Read(client,adapter.Id));
                        }
                        catch(Win32Exception error) { failure=error; }
                    }
                    if(result.Count==0 && failure!=null) throw failure;
                    return Sort(result);
                }
                finally { WlanCloseHandle(client,IntPtr.Zero); }
            },token);
        }

        private static void Update(IntPtr client,Guid id,CancellationToken token)
        {
            const int acm=8,scanComplete=7,scanFailed=8;
            using(var ready=new ManualResetEventSlim())
            {
                Notify handler=delegate(ref Notification n,IntPtr context) {
                    if(n.Source==acm && n.Adapter==id && (n.Code==scanComplete || n.Code==scanFailed)) ready.Set();
                };
                int previous;
                Check(WlanRegisterNotification(client,acm,false,handler,IntPtr.Zero,IntPtr.Zero,out previous));
                try
                {
                    Check(WlanScan(client,ref id,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero));
                    ready.Wait(4000,token);
                }
                finally
                {
                    WlanRegisterNotification(client,0,false,null,IntPtr.Zero,IntPtr.Zero,out previous);
                    GC.KeepAlive(handler);
                }
            }
        }

        // Associate through a Windows profile even on the first connection. Closing the UI or
        // the client handle only stops our observation; the WLAN service owns the connection.
        internal static string EnsureProfile(WifiNetwork target,string password,Func<string,bool,uint> save)
        {
            if(target.Saved) return target.Profile;
            // Only a retry in this dialog may update the profile this attempt just created.
            string name=target.CreatedProfile ?? target.Name;
            const uint alreadyExists=183;
            uint error=save(target.ProfileXml(name,password),target.CreatedProfile!=null);
            if(error==alreadyExists && target.CreatedProfile==null)
            {
                name="Qige-"+target.Hex+"-"+target.Auth;
                error=save(target.ProfileXml(name,password),false);
            }
            Check(error);
            target.CreatedProfile=name;
            return name;
        }

        private static bool SameNetwork(WifiNetwork target,WifiNetwork current)
        {
            return target.Adapter==current.Adapter && target.Ssid.SequenceEqual(current.Ssid) &&
                target.Auth==current.Auth && target.Cipher==current.Cipher;
        }

        internal static bool MatchesConnection(WifiNetwork target,WifiNetwork current)
        {
            return target.Connected && current.Connected && SameNetwork(target,current) &&
                (!target.Saved || target.Profile==current.Profile);
        }

        internal static bool CanForget(WifiNetwork target,IEnumerable<WifiNetwork> available)
        {
            if(!target.Saved || target.Connected) return false;
            bool found=false;
            foreach(var current in available)
            {
                if(current.Adapter!=target.Adapter || current.Profile!=target.Profile) continue;
                if(current.Connected || !SameNetwork(target,current)) return false;
                found=true;
            }
            return found;
        }

        internal static Task<bool> Forget(WifiNetwork target,CancellationToken token)
        {
            return Task.Run(()=>{
                var client=Open();
                try
                {
                    var adapter=target.Adapter;
                    // The profile name can differ from the SSID. Refresh stale selections without deleting anything.
                    if(!CanForget(target,Read(client,adapter))) return true;
                    token.ThrowIfCancellationRequested();
                    const uint notFound=1168;
                    uint result=WlanDeleteProfile(client,ref adapter,target.Profile,IntPtr.Zero);
                    if(result!=notFound) Check(result);
                    return true;
                }
                finally { WlanCloseHandle(client,IntPtr.Zero); }
            },token);
        }

        internal static Task<bool> Disconnect(WifiNetwork target,CancellationToken token)
        {
            return Task.Run(async ()=>{
                var client=Open();
                try
                {
                    // WlanDisconnect acts on the adapter. Never retry it or act on a stale selection.
                    var adapter=target.Adapter;
                    Func<bool> stillConnected=()=>Read(client,adapter).Any(n=>MatchesConnection(target,n));
                    if(!stillConnected()) return true;
                    token.ThrowIfCancellationRequested();
                    Check(WlanDisconnect(client,ref adapter,IntPtr.Zero));
                    for(int i=0;i<20;i++)
                    {
                        await Task.Delay(250,token).ConfigureAwait(false);
                        if(!stillConnected()) return true;
                    }
                    return false;
                }
                finally { WlanCloseHandle(client,IntPtr.Zero); }
            },token);
        }

        internal static Task<bool> Connect(WifiNetwork target,string password,CancellationToken token)
        {
            return Task.Run(async ()=>{
                var client=Open();
                try
                {
                    token.ThrowIfCancellationRequested();
                    var profile=EnsureProfile(target,password,(xml,overwrite)=>{
                        const uint currentUser=2;
                        uint reason;
                        return WlanSetProfile(client,ref target.Adapter,currentUser,xml,IntPtr.Zero,overwrite,IntPtr.Zero,out reason);
                    });
                    password=null;
                    var parameters=new Parameters { BssType=1,Mode=0,Profile=profile };
                    Check(WlanConnect(client,ref target.Adapter,ref parameters,IntPtr.Zero));
                    for(int i=0;i<30;i++)
                    {
                        await Task.Delay(500,token).ConfigureAwait(false);
                        if(Read(client,target.Adapter).Any(n=>n.Connected && n.Hex==target.Hex && n.Auth==target.Auth))
                        {
                            target.Profile=profile;
                            return true;
                        }
                    }
                    return false;
                }
                finally { WlanCloseHandle(client,IntPtr.Zero); }
            },token);
        }
    }
}
