using System;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Qige
{
    // Shared by the release script and the launcher. Use raw bytes, including embedded resources.
    public static class UpdateDelta
    {
        private const long Raw=1, IgnoreFileSizeLimit=0x20000;

        public static string AssetName(Version source) { return "Qige-from-v"+source.ToString(3)+".delta"; }

        public static bool Supports(Version source,Version target,bool separate=false)
        {
            // Legacy release attachments used a fixed window. A dedicated feed lists each supported base explicitly.
            return source.Major==target.Major && source.Minor==target.Minor &&
                target.Build>source.Build && (separate || target.Build-source.Build<=3);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Input
        {
            public IntPtr Data;
            public UIntPtr Length;
            public int Editable;
        }

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("msdelta.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
        private static extern bool CreateDeltaW(long types,long set,long reset,string source,string target,
            string sourceOptions,string targetOptions,Input options,IntPtr time,uint hash,string patch);

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("msdelta.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
        private static extern bool ApplyDeltaW(long flags,string source,string patch,string target);

        public static void Create(string source,string target,string patch)
        {
            if(!CreateDeltaW(Raw,IgnoreFileSizeLimit,0,source,target,null,null,new Input(),IntPtr.Zero,0,patch))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        public static void Apply(string source,string patch,string target)
        {
            if(!ApplyDeltaW(0,source,patch,target)) throw new Win32Exception(Marshal.GetLastWin32Error());
        }
    }
}
