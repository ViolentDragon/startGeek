using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace Qige
{
    // The launcher still checks
    // the executable's full path, packaged identity and creation time after a hit.
    internal sealed class ProcessScan
    {
        [UnmanagedFunctionPointer(CallingConvention.Winapi,CharSet=CharSet.Unicode)]
        private delegate int Scan(uint session,uint own,int packaged,string input,int length,[In] int[] offsets,
            [Out] uint[] pairs,int capacity);
        private static readonly Lazy<Scan> native=new Lazy<Scan>(()=>NativeCore.Bind<Scan>("qige_processes"));
        private readonly string names;
        private readonly int[] offsets=new int[261];
        private uint[] pairs=new uint[128];

        internal ProcessScan(IEnumerable<string> executables)
        {
            var text=new StringBuilder();
            foreach(var name in executables.Where(n=>n.Length>0 && n.Length<260).OrderBy(n=>n.Length))
            {
                text.Append(name);
                offsets[name.Length+1]+=name.Length;
            }
            for(int i=1;i<offsets.Length;i++) offsets[i]+=offsets[i-1];
            names=text.ToString();
        }

        // One worker per catalog. A busy desktop may need a larger buffer once.
        internal int Read(uint session,uint own,bool packages,out uint[] result)
        {
            result=null;
            var scan=native.Value;
            if(scan==null) return -1;
            for(int i=0;i<3;i++)
            {
                int count=scan(session,own,packages ? 1 : 0,names,names.Length,offsets,pairs,pairs.Length/2);
                if(count<0 || count>65536) return -1;
                if(count<=pairs.Length/2) { result=pairs;return count; }
                pairs=new uint[2*(count+32)];
            }
            return -1;
        }

    }
}
