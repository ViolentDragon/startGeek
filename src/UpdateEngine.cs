using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace Qige
{
    internal static class UpdateEngine
    {
        [StructLayout(LayoutKind.Sequential)]
        internal struct Numbers { internal int Major,Minor,Build; }
        [UnmanagedFunctionPointer(CallingConvention.Winapi,CharSet=CharSet.Unicode)]
        internal delegate int ReadVersion(string value,int length,out Numbers numbers);
        internal delegate int IsSlow(long bytes,double elapsed,long remaining);
        internal delegate long Retry(long offset,long downloaded,long size,int flags);
        internal delegate int ReadHash(SafeFileHandle file,[Out]byte[] digest,int size);
        [UnmanagedFunctionPointer(CallingConvention.Winapi,CharSet=CharSet.Unicode)]
        internal delegate int Swap(string package,string target,string backup);
        internal static readonly ReadVersion Parse=NativeCore.Bind<ReadVersion>("qige_version");
        internal static readonly IsSlow Slow=NativeCore.Bind<IsSlow>("qige_update_slow");
        internal static readonly Retry Resume=NativeCore.Bind<Retry>("qige_resume");
        internal static readonly ReadHash Digest=NativeCore.Bind<ReadHash>("qige_digest");
        internal static readonly Swap Replace=NativeCore.Bind<Swap>("qige_replace");

        internal static byte[] FileDigest(string path)
        {
            return FileDigest(path,FileShare.Read);
        }

        internal static byte[] FileDigest(string path,FileShare share)
        {
            using(var file=new FileStream(path,FileMode.Open,FileAccess.Read,share))
            {
                if(Digest!=null)
                {
                    var result=new byte[32];
                    if(Digest(file.SafeFileHandle,result,result.Length)!=0) return result;
                    file.Seek(0,SeekOrigin.Begin);
                }
                using(var sha=SHA256.Create()) return sha.ComputeHash(file);
            }
        }
    }
}
