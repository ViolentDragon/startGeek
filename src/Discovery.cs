using System;
using System.Collections.Concurrent;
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

        public static Discovery Scan(string folder, bool recursive, CancellationToken cancellation, Action<AppEntry> report = null)
        {
            var result = new Discovery();
            var paths = EnumerateLaunchers(folder, recursive, cancellation, result);
            var options = new ParallelOptions { CancellationToken = cancellation, MaxDegreeOfParallelism = 8 };
            Parallel.ForEach(Partitioner.Create(paths, EnumerablePartitionerOptions.NoBuffering), options, path =>
            {
                var entry = result.ReadLauncher(path);
                if (entry == null) return;
                lock (result.Entries) result.Entries.Add(entry);
                if (report != null) report(entry);
            });
            return result;
        }

        private static IEnumerable<string> EnumerateLaunchers(string folder, bool recursive, CancellationToken cancellation, Discovery result)
        {
            var remaining = new Queue<DirectoryInfo>();
            remaining.Enqueue(new DirectoryInfo(folder));
            while (remaining.Count > 0)
            {
                cancellation.ThrowIfCancellationRequested();
                var current = remaining.Dequeue();
                FileSystemInfo[] items;
                try
                {
                    // Reuse the attributes returned by enumeration.
                    items = current.GetFileSystemInfos();
                }
                catch (IOException) { Interlocked.Increment(ref result.Skipped); continue; }
                catch (UnauthorizedAccessException) { Interlocked.Increment(ref result.Skipped); continue; }

                foreach (var item in items)
                {
                    cancellation.ThrowIfCancellationRequested();
                    var directory = item as DirectoryInfo;
                    if (directory != null)
                    {
                        // Junctions and symbolic directories may point outside the selected tree or loop back.
                        if (recursive && !LauncherFiles.IsDependencyDirectory(directory.Name) &&
                            (directory.Attributes & FileAttributes.ReparsePoint) == 0)
                            remaining.Enqueue(directory);
                    }
                    else if (LauncherFiles.IsLaunchFile(item.Name)) yield return item.FullName;
                }
            }
        }

        private AppEntry ReadLauncher(string path)
        {
            try { return LauncherFiles.Read(path); }
            catch (IOException) { Interlocked.Increment(ref Skipped); }
            catch (UnauthorizedAccessException) { Interlocked.Increment(ref Skipped); }
            return null;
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
                foreach (string path in EnumerateLaunchers(folder, true, cancellation, result))
                {
                    var entry = result.ReadLauncher(path);
                    if (entry != null) result.Entries.Add(entry);
                }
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
