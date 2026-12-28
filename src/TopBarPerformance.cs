using System;
using System.Runtime.InteropServices;

namespace Qige
{
    internal sealed class TopBarPerformance
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct MemoryStatus
        {
            internal uint Size,Load;
            internal ulong TotalPhysical,AvailablePhysical,TotalPage,AvailablePage,TotalVirtual,AvailableVirtual,Extended;
        }

        [DllImport("kernel32.dll")] private static extern bool GetSystemTimes(out long idle,out long kernel,out long user);
        [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
        private long lastIdle,lastTotal;

        internal int Cpu { get; private set; }
        internal int Memory { get; private set; }

        internal void Sample(TopBarItem items)
        {
            long idle,kernel,user;
            if((items & TopBarItem.Cpu)!=0 && GetSystemTimes(out idle,out kernel,out user))
            {
                // GetSystemTimes counts idle ticks in kernel time.
                long total=kernel+user;
                if(lastTotal==0 || total<lastTotal) Cpu=-1;
                else if(total>lastTotal)
                    Cpu=(int)Math.Round(100*Math.Max(0,Math.Min(1,1-(double)(idle-lastIdle)/(total-lastTotal))));
                lastIdle=idle;
                lastTotal=total;
            }
            else { Cpu=-1;lastTotal=0; }
            if((items & TopBarItem.Memory)==0) { Memory=-1;return; }
            var status=new MemoryStatus { Size=(uint)Marshal.SizeOf(typeof(MemoryStatus)) };
            Memory=GlobalMemoryStatusEx(ref status) ? (int)status.Load : -1;
        }
    }
}
