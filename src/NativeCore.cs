using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Qige
{
    // Only load the exact bytes shipped with this assembly. If a policy blocks
    // native code, each subsystem still has its managed implementation.
    internal static partial class NativeCore
    {
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
        private static extern IntPtr LoadLibraryEx(string path,IntPtr file,uint flags);
        [DllImport("kernel32.dll",ExactSpelling=true,CharSet=CharSet.Ansi)]
        private static extern IntPtr GetProcAddress(IntPtr module,string name);
        [DllImport("kernel32.dll")] private static extern bool FreeLibrary(IntPtr module);

        private static readonly Lazy<IntPtr> library=new Lazy<IntPtr>(Load);
        private delegate int VersionCheck();
        internal static T Bind<T>(string name) where T:class
        {
            var module=library.Value;
            if(module==IntPtr.Zero) return null;
            var proc=GetProcAddress(module,name);
            return proc==IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer(proc,typeof(T)) as T;
        }

        private static IntPtr Load()
        {
            using(var locked=Open("Qige.Core.dll"))
            {
                if(locked==null) return IntPtr.Zero;
                var module=LoadLibraryEx(locked.Name,IntPtr.Zero,0x800);
                if(module==IntPtr.Zero) return IntPtr.Zero;
                var check=GetProcAddress(module,"qige_abi");
                if(check!=IntPtr.Zero &&
                    ((VersionCheck)Marshal.GetDelegateForFunctionPointer(check,typeof(VersionCheck)))()==1)
                    return module;
                FreeLibrary(module);
                return IntPtr.Zero;
            }
        }

        internal static FileStream Open(string name)
        {
            if(IntPtr.Size!=8 || (name!="Qige.Core.dll" && name!="Qige.Guard.exe")) return null;
            FileStream input=null;
            try
            {
                using(var source=Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
                using(var hash=SHA256.Create())
                {
                    if(source==null) return null;
                    var id=BitConverter.ToString(hash.ComputeHash(source)).Replace("-","");
                    var dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "QigeLauncher","Runtime",id);
                    Directory.CreateDirectory(dir);
                    var path=Path.Combine(dir,name);
                    if(!File.Exists(path))
                    {
                        string temp=Path.Combine(dir,Guid.NewGuid().ToString("N")+".tmp");
                        try
                        {
                            source.Position=0;
                            using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                                source.CopyTo(output);
                            try { File.Move(temp,path); }
                            catch(IOException) { if(!File.Exists(path)) throw; }
                        }
                        finally { if(File.Exists(temp)) File.Delete(temp); }
                    }
                    input=File.OpenRead(path);
                    if(input.Length!=source.Length || BitConverter.ToString(hash.ComputeHash(input)).Replace("-","")!=id)
                        return null;
                    var locked=input;
                    input=null;
                    return locked;
                }
            }
            catch(IOException) { return null; }
            catch(UnauthorizedAccessException) { return null; }
            catch(System.Security.SecurityException) { return null; }
            catch(CryptographicException) { return null; }
            finally { if(input!=null) input.Dispose(); }
        }
    }
}
