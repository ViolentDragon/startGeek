using System;
using System.Drawing;
using System.Management;
using System.Runtime.InteropServices;
using Screen = Qige.DesktopDisplay;

namespace Qige
{
    // All hardware calls run off the dispatcher. Only target the screen containing the Dock.
    internal static class DockBrightness
    {
        internal static int? Adjust(Point location,int? value)
        {
            var screen=Screen.FromPoint(location);
            if(!screen.Bounds.Contains(location)) return null;
            string name=DevicePath(screen.DeviceName);
            try
            {
                var level=InternalPanel(name,value);
                if(level.HasValue) return level;
            }
            catch(ManagementException) { }
            catch(UnauthorizedAccessException) { }
            catch(COMException) { }

            // DDC/CI monitors have their own ranges. Never keep native handles between calls.
            var monitor=MonitorFromPoint(location,0);
            uint count;
            if(monitor==IntPtr.Zero || !GetNumberOfPhysicalMonitorsFromHMONITOR(monitor,out count) || count!=1)
                return null;
            var physical=new PhysicalMonitor[1];
            if(!GetPhysicalMonitorsFromHMONITOR(monitor,1,physical)) return null;
            try
            {
                var handle=physical[0].Handle;
                uint min,current,max;
                if(!GetMonitorBrightness(handle,out min,out current,out max) || max<=min || current<min || current>max)
                    return null;
                if(value.HasValue)
                {
                    current=min+(uint)Math.Round((max-min)*(double)Math.Max(0,Math.Min(100,value.Value))/100);
                    if(!SetMonitorBrightness(handle,current)) return null;
                }
                return (int)Math.Round((current-min)*100.0/(max-min));
            }
            finally { DestroyPhysicalMonitors(1,physical); }
        }

        private static string DevicePath(string display)
        {
            var info=new DisplayDevice { Size=Marshal.SizeOf(typeof(DisplayDevice)) };
            if(!EnumDisplayDevices(display,0,ref info,1) || String.IsNullOrEmpty(info.Id)) return null;
            // Convert the monitor interface path into the instance prefix used by WMI.
            var parts=info.Id.Split('#');
            return parts.Length<4 ? null : @"DISPLAY\"+parts[1]+@"\"+parts[2]+"_";
        }

        private static int? InternalPanel(string device,int? value)
        {
            if(device==null) return null;
            string table=value.HasValue ? "WmiMonitorBrightnessMethods" : "WmiMonitorBrightness";
            using(var query=new ManagementObjectSearcher(@"root\wmi","SELECT * FROM "+table+" WHERE Active=TRUE"))
            using(var rows=query.Get())
            {
                foreach(ManagementObject row in rows)
                using(row)
                {
                    if(!Convert.ToString(row["InstanceName"]).StartsWith(device,StringComparison.OrdinalIgnoreCase)) continue;
                    if(!value.HasValue) return Convert.ToInt32(row["CurrentBrightness"]);
                    byte level=(byte)Math.Max(0,Math.Min(100,value.Value));
                    var result=row.InvokeMethod("WmiSetBrightness",new object[]{(uint)0,level});
                    return Convert.ToUInt32(result)==0 ? (int?)level : null;
                }
            }
            return null;
        }

        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
        private struct DisplayDevice
        {
            public int Size;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)] public string Name;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)] public string Description;
            public uint Flags;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)] public string Id;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)] public string Key;
        }
        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
        private struct PhysicalMonitor
        {
            public IntPtr Handle;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)] public string Description;
        }
        [DllImport("user32.dll",CharSet=CharSet.Unicode)]
        private static extern bool EnumDisplayDevices(string name,uint index,ref DisplayDevice device,uint flags);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(Point location,uint flags);
        [DllImport("dxva2.dll")] private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr monitor,out uint count);
        [DllImport("dxva2.dll")] private static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr monitor,uint count,[Out] PhysicalMonitor[] items);
        [DllImport("dxva2.dll")] private static extern bool DestroyPhysicalMonitors(uint count,[In] PhysicalMonitor[] items);
        [DllImport("dxva2.dll")] private static extern bool GetMonitorBrightness(IntPtr monitor,out uint min,out uint current,out uint max);
        [DllImport("dxva2.dll")] private static extern bool SetMonitorBrightness(IntPtr monitor,uint value);
    }
}
