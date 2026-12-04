using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace Qige
{
    internal sealed class Discovery
    {
        public readonly List<AppEntry> Entries = new List<AppEntry>();
        public int Skipped;

        public static Discovery Scan(string folder, bool recursive, CancellationToken cancellation)
        {
            var result = new Discovery();
            var remaining = new Stack<string>();
            remaining.Push(folder);
            while (remaining.Count > 0)
            {
                cancellation.ThrowIfCancellationRequested();
                string current = remaining.Pop();
                try
                {
                    foreach (string item in Directory.EnumerateFileSystemEntries(current))
                    {
                        cancellation.ThrowIfCancellationRequested();
                        try
                        {
                            var attributes = File.GetAttributes(item);
                            if ((attributes & FileAttributes.Directory) != 0)
                            {
                                // Junctions and symbolic directories may point outside the selected tree or loop back.
                                if (recursive && (attributes & FileAttributes.ReparsePoint) == 0 && !LauncherFiles.IsDependencyDirectory(item))
                                    remaining.Push(item);
                            }
                            else
                            {
                                var entry = LauncherFiles.Read(item);
                                if (entry != null) result.Entries.Add(entry);
                            }
                        }
                        catch (IOException) { result.Skipped++; }
                        catch (UnauthorizedAccessException) { result.Skipped++; }
                    }
                }
                catch (IOException) { result.Skipped++; }
                catch (UnauthorizedAccessException) { result.Skipped++; }
            }
            return result;
        }

        public static Task<Discovery> StartMenu(CancellationToken cancellation)
        {
            var completion = new TaskCompletionSource<Discovery>();
            var worker = new Thread(() =>
            {
                try { completion.SetResult(ReadStartMenu(cancellation)); }
                catch (OperationCanceledException) { completion.SetCanceled(); }
                catch (Exception error) { completion.SetException(error); }
            });
            worker.IsBackground = true;
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
            return completion.Task;
        }

        private static Discovery ReadStartMenu(CancellationToken cancellation)
        {
            var result = new Discovery();
            foreach (var location in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms })
            {
                string folder = Environment.GetFolderPath(location);
                if (String.IsNullOrEmpty(folder) || !Directory.Exists(folder)) continue;
                var scan = Scan(folder, true, cancellation);
                result.Entries.AddRange(scan.Entries);
                result.Skipped += scan.Skipped;
            }

            // AppsFolder supplies packaged apps without ordinary Start Menu shortcuts.
            dynamic shell = null;
            dynamic apps = null;
            dynamic items = null;
            try
            {
                shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
                apps = shell.NameSpace("shell:AppsFolder");
                if (apps == null) return result;
                items = apps.Items();
                var names = new HashSet<string>(result.Entries.Select(entry => entry.Name), StringComparer.CurrentCultureIgnoreCase);
                for (int index = 0; index < (int)items.Count; index++)
                {
                    cancellation.ThrowIfCancellationRequested();
                    dynamic item = items.Item(index);
                    try
                    {
                        string name = (string)item.Name;
                        string id = (string)item.Path;
                        if (!String.IsNullOrWhiteSpace(name) && !String.IsNullOrWhiteSpace(id) &&
                            id.Contains("!") && id.IndexOfAny(new[] { '"', '\\', '/' }) < 0 && names.Add(name))
                        {
                            result.Entries.Add(new AppEntry { Name = name, Target = AppEntry.ShellPrefix + id, Category = "" });
                        }
                    }
                    finally { Release(item); }
                }
            }
            catch (COMException) { result.Skipped++; }
            catch (Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { result.Skipped++; }
            finally { Release(items); Release(apps); Release(shell); }
            return result;
        }

        private static void Release(object item)
        {
            if (item != null && Marshal.IsComObject(item)) Marshal.FinalReleaseComObject(item);
        }

        private static readonly SemaphoreSlim IconWorkers = new SemaphoreSlim(4);

        public static async Task<BitmapSource> LoadIcon(AppEntry entry)
        {
            await IconWorkers.WaitAsync().ConfigureAwait(false);
            try { return await Task.Run(() => ReadIcon(entry.Target)).ConfigureAwait(false); }
            finally { IconWorkers.Release(); }
        }

        private static BitmapSource ReadIcon(string path)
        {
            Guid iid = typeof(IShellItemImageFactory).GUID;
            IShellItemImageFactory factory;
            if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out factory) >= 0)
            {
                IntPtr bitmap = IntPtr.Zero;
                try
                {
                    if (factory.GetImage(new System.Drawing.Size(64, 64), 5, out bitmap) >= 0 && bitmap != IntPtr.Zero)
                    {
                        var image = Imaging.CreateBitmapSourceFromHBitmap(bitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                        image.Freeze();
                        return image;
                    }
                }
                finally
                {
                    if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
                    Marshal.ReleaseComObject(factory);
                }
            }
            var info = new FileInfo();
            SHGetFileInfo(path, 0, ref info, (uint)Marshal.SizeOf(typeof(FileInfo)), 0x100);
            if (info.Icon == IntPtr.Zero) return null;
            try
            {
                var image = Imaging.CreateBitmapSourceFromHIcon(info.Icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                image.Freeze();
                return image;
            }
            finally { DestroyIcon(info.Icon); }
        }

        [ComImport, Guid("BCC18B79-BA16-442F-80C4-8A59C30C463B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItemImageFactory
        {
            [PreserveSig] int GetImage(System.Drawing.Size size, uint flags, out IntPtr bitmap);
        }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHCreateItemFromParsingName(string path, IntPtr context, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory item);
        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr bitmap);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct FileInfo
        {
            public IntPtr Icon;
            public int Index;
            public uint Attributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DisplayName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SHGetFileInfo(string path, uint attributes, ref FileInfo info, uint size, uint flags);
        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr icon);
    }
}
