using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Qige
{
    internal sealed class UsbVolume
    {
        internal readonly string Mount, VolumePath, Label;
        internal string Display { get { return Label + " (" + Mount.TrimEnd('\\') + ")"; } }

        internal UsbVolume(string mount,string volumePath,string label)
        {
            Mount = mount;
            VolumePath = volumePath;
            Label = String.IsNullOrWhiteSpace(label) ? "U 盘" : label;
        }

        internal static UsbVolume[] FindConnected()
        {
            var found = new List<UsbVolume>();
            string boot = Path.GetPathRoot(Environment.SystemDirectory);
            foreach (var drive in DriveInfo.GetDrives())
            {
                try
                {
                    if (String.Equals(drive.Name,boot,StringComparison.OrdinalIgnoreCase)) continue;
                    var type = drive.DriveType;
                    if (type != DriveType.Removable && type != DriveType.Fixed) continue;
                    if (!IsUsb(drive.Name,type) || !drive.IsReady) continue;
                    var name = new StringBuilder(64);
                    if (GetVolumeNameForVolumeMountPoint(drive.Name,name,name.Capacity))
                        found.Add(new UsbVolume(drive.Name,name.ToString(),drive.VolumeLabel));
                }
                catch (IOException) { /* Media can disappear during enumeration. */ }
                catch (UnauthorizedAccessException) { }
            }
            return found.ToArray();
        }

        private static bool IsUsb(string mount,DriveType type)
        {
            // Also recognize USB storage that Windows reports as a fixed disk.
            using (var volume = CreateFile(@"\\.\" + mount.TrimEnd('\\'),0,7,IntPtr.Zero,3,0,IntPtr.Zero))
            {
                var descriptor = new byte[1024];
                int count;
                // StorageDeviceProperty, PropertyStandardQuery. BusType is at byte 28.
                if (!volume.IsInvalid && DeviceIoControl(volume,0x002D1400,new byte[12],12,
                    descriptor,descriptor.Length,out count,IntPtr.Zero) && count >= 32)
                {
                    int bus = BitConverter.ToInt32(descriptor,28);
                    if (bus != 0) return bus == 7;
                }
                return type == DriveType.Removable;
            }
        }

        internal void CopyFile(string source,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (Directory.Exists(source)) throw new IOException("请拖入文件，文件夹可先打包。");
            string leaf = Path.GetFileName(source);
            if (String.IsNullOrEmpty(leaf) || leaf.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new IOException("文件名无效。");
            // Address the selected volume itself, even if Windows reassigns its drive letter.
            string temp = VolumePath + ".qige-" + Guid.NewGuid().ToString("N") + ".tmp";
            bool clean = true;
            try
            {
                CopyProgress progress = (total,done,streamSize,streamDone,number,reason,from,to,data) =>
                    token.IsCancellationRequested ? 1u : 0u;
                if (!CopyFileEx(source,temp,progress,IntPtr.Zero,IntPtr.Zero,1))
                {
                    int error = Marshal.GetLastWin32Error();
                    if (error == 80 || error == 183) clean = false;
                    token.ThrowIfCancellationRequested();
                    throw new Win32Exception(error);
                }
                string stem = Path.GetFileNameWithoutExtension(leaf), ext = Path.GetExtension(leaf);
                for (int n=1; ; n++)
                {
                    token.ThrowIfCancellationRequested();
                    string target = VolumePath + (n == 1 ? leaf : stem + " (" + n + ")" + ext);
                    if (MoveFileEx(temp,target,0)) { clean = false; return; }
                    int error = Marshal.GetLastWin32Error();
                    if (error != 80 && error != 183 && !(error == 5 && GetFileAttributes(target) != UInt32.MaxValue))
                        throw new Win32Exception(error);
                }
            }
            finally
            {
                if (clean && !DeleteFile(temp) && Marshal.GetLastWin32Error() == 5)
                {
                    SetFileAttributes(temp,0x80);
                    DeleteFile(temp);
                }
            }
        }

        private delegate uint CopyProgress(long total,long copied,long streamSize,long streamCopied,uint stream,
            uint reason,IntPtr source,IntPtr destination,IntPtr data);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        private static extern bool CopyFileEx(string source,string target,CopyProgress progress,IntPtr data,IntPtr cancel,uint flags);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        private static extern bool MoveFileEx(string source,string target,uint flags);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        private static extern bool DeleteFile(string path);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
        private static extern uint GetFileAttributes(string path);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
        private static extern bool SetFileAttributes(string path,uint flags);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
        private static extern bool GetVolumeNameForVolumeMountPoint(string mount,StringBuilder name,int size);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
        private static extern SafeFileHandle CreateFile(string path,uint access,uint share,IntPtr security,uint creation,uint flags,IntPtr template);
        [DllImport("kernel32.dll")]
        private static extern bool DeviceIoControl(SafeFileHandle file,uint code,byte[] input,int inputSize,
            [Out] byte[] output,int outputSize,out int count,IntPtr overlapped);
    }
}
