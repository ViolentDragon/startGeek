using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Qige
{
    // Only the background-app feature loads this module. The launcher still checks
    // the executable's full path, packaged identity and creation time after a hit.
    internal sealed class ProcessScan
    {
        [UnmanagedFunctionPointer(CallingConvention.Winapi,CharSet=CharSet.Unicode)]
        private delegate int Scan(uint session,uint own,int packaged,string input,int length,[In] int[] offsets,
            [Out] uint[] pairs,int capacity);
        private static readonly Lazy<Scan> native=new Lazy<Scan>(Load);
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

        [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
        private static extern IntPtr LoadLibraryEx(string path,IntPtr file,uint flags);
        [DllImport("kernel32.dll",ExactSpelling=true,CharSet=CharSet.Ansi)]
        private static extern IntPtr GetProcAddress(IntPtr module,string name);
        [DllImport("kernel32.dll")] private static extern bool FreeLibrary(IntPtr module);

        private static Scan Load()
        {
            if(IntPtr.Size!=8) return null;
            try
            {
                using(var source=Assembly.GetExecutingAssembly().GetManifestResourceStream("Qige.ProcessScan.dll"))
                using(var hash=SHA256.Create())
                {
                    if(source==null) return null;
                    var id=BitConverter.ToString(hash.ComputeHash(source)).Replace("-","");
                    var dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "QigeLauncher","Runtime",id);
                    Directory.CreateDirectory(dir);
                    var path=Path.Combine(dir,"Qige.ProcessScan.dll");
                    if(!File.Exists(path))
                    {
                        source.Position=0;
                        using(var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                            source.CopyTo(output);
                    }
                    // Hold a read lock across verification and loading, and resolve imports in System32.
                    using(var input=File.OpenRead(path))
                    {
                        if(input.Length!=source.Length || BitConverter.ToString(hash.ComputeHash(input)).Replace("-","")!=id)
                            return null;
                        var module=LoadLibraryEx(path,IntPtr.Zero,0x800);
                        if(module==IntPtr.Zero) return null;
                        var proc=GetProcAddress(module,"qige_processes");
                        if(proc==IntPtr.Zero) { FreeLibrary(module);return null; }
                        return (Scan)Marshal.GetDelegateForFunctionPointer(proc,typeof(Scan));
                    }
                }
            }
            catch(IOException) { return null; }
            catch(UnauthorizedAccessException) { return null; }
            catch(System.Security.SecurityException) { return null; }
            catch(CryptographicException) { return null; }
        }
    }
}
