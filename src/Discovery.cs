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

        public static Discovery Scan(string folder, bool recursive, CancellationToken cancellation, Action<AppEntry> report = null,
            bool includeUnverified = false)
        {
            var result = new Discovery();
            var index = new FolderEntryIndex(folder, cancellation, result);
            var paths = EnumerateLaunchers(folder, recursive, cancellation, result, true);
            var verifiedTargets = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
            var pending = new ConcurrentBag<string>();
            var identities = new HashSet<string>(StringComparer.Ordinal);
            Action<AppEntry, string, string, string> publish = (entry, target, arguments, directory) =>
            {
                string identity = target.ToUpperInvariant() + "\0" + arguments + "\0" + directory.ToUpperInvariant();
                lock (result.Entries)
                {
                    if (!identities.Add(identity)) return;
                    if (!entry.Unverified) verifiedTargets.TryAdd(target, 0);
                    if (arguments.Length == 0 && directory.Length == 0) entry.ScanTarget = target;
                    result.Entries.Add(entry);
                }
                if (report != null) report(entry);
            };
            Action<LauncherFiles.Shortcut> publishLink = link =>
            {
                string name;
                // Squirrel's Update.exe is an app launcher only with the arguments checked in ReadShortcut.
                if (link.Target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                    !Path.GetFileName(link.Target).Equals("Update.exe", StringComparison.OrdinalIgnoreCase) &&
                    !LauncherFiles.ReadApplicationName(link.Target, out name)) return;
                publish(AppEntry.FromFile(link.Path, "", false), link.Target, link.Arguments, link.WorkingDirectory);
            };
            var options = new ParallelOptions { CancellationToken = cancellation, MaxDegreeOfParallelism = 8 };
            Parallel.ForEach(Partitioner.Create(paths, EnumerablePartitionerOptions.NoBuffering), options, path =>
            {
                try
                {
                    if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                    {
                        var link = LauncherFiles.ReadShortcut(path, true);
                        if (link != null) publishLink(link);
                        return;
                    }
                    List<LauncherFiles.Shortcut> links;
                    if (index.Shortcuts.TryGetValue(path, out links))
                    {
                        foreach (var link in links) publishLink(link);
                    }
                    else if (index.Registered.Contains(path) || path.EndsWith(".appref-ms", StringComparison.OrdinalIgnoreCase) ||
                        LauncherFiles.IsPortableMain(path))
                    {
                        var entry = result.ReadLauncher(path);
                        if (entry != null) publish(entry, path, "", "");
                    }
                    else if (includeUnverified) pending.Add(path);
                }
                catch (IOException) { Interlocked.Increment(ref result.Skipped); }
                catch (UnauthorizedAccessException) { Interlocked.Increment(ref result.Skipped); }
            });
            Parallel.ForEach(pending, options, path =>
            {
                if (verifiedTargets.ContainsKey(path)) return;
                var candidate = result.ReadLauncher(path);
                if (candidate == null) return;
                candidate.Unverified = true;
                publish(candidate, path, "", "");
            });
            result.RemoveCopies();
            return result;
        }

        private void RemoveCopies()
        {
            var unique = ApplicationCopy.Unique(Entries);
            if(ReferenceEquals(unique,Entries)) return;
            Entries.Clear();
            Entries.AddRange(unique);
        }

        private static readonly HashSet<string> ExtensionFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "plugins", "plug-ins", "desktop-plugins", "extensions", "addons", "add-ins", "ApplicationPlugins"
        };

        internal static IEnumerable<string> EnumerateLaunchers(string folder, bool recursive, CancellationToken cancellation,
            Discovery result, bool skipExtensions = false)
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
                            !(skipExtensions && ExtensionFolders.Contains(directory.Name)) &&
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
                try
                {
                    var result = ReadStartMenu(cancellation);
                    result.RemoveCopies();
                    completion.SetResult(result);
                }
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
            var names=new HashSet<string>(result.Entries.Select(entry=>entry.Name),StringComparer.CurrentCultureIgnoreCase);
            if(Installed!=null)
            {
                int count=Installed((label,length,path,characters)=>{
                    if(cancellation.IsCancellationRequested) return 0;
                    var title=Marshal.PtrToStringUni(label,length);
                    if(!String.IsNullOrWhiteSpace(title) && names.Add(title))
                        result.Entries.Add(new AppEntry {Name=title,Target=AppEntry.ShellPrefix+
                            Marshal.PtrToStringUni(path,characters),Category=""});
                    return 1;
                });
                cancellation.ThrowIfCancellationRequested();
                if(count<0) result.Skipped++;
                return result;
            }
            object shell = null;
            object apps = null;
            object items = null;
            try
            {
                shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
                apps = Automation.Call(shell,"NameSpace","shell:AppsFolder");
                if (apps == null) return result;
                items = Automation.Call(apps,"Items");
                int count=(int)Automation.Get(items,"Count");
                for (int index = 0; index < count; index++)
                {
                    cancellation.ThrowIfCancellationRequested();
                    object item = Automation.Call(items,"Item",index);
                    try
                    {
                        string name = (string)Automation.Get(item,"Name");
                        string id = (string)Automation.Get(item,"Path");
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
            catch (MissingMemberException) { result.Skipped++; }
            finally { Release(items); Release(apps); Release(shell); }
            return result;
        }

        internal delegate int AppReceiver(IntPtr title,int length,IntPtr path,int characters);
        internal delegate int ReadApps(AppReceiver receive);
        internal static readonly ReadApps Installed=NativeCore.Bind<ReadApps>("qige_registered_apps");

        private static void Release(object item)
        {
            if (item != null && Marshal.IsComObject(item)) Marshal.FinalReleaseComObject(item);
        }

        private static readonly SemaphoreSlim IconWorkers = new SemaphoreSlim(4);

        [UnmanagedFunctionPointer(CallingConvention.Winapi,CharSet=CharSet.Unicode)]
        private delegate int Stat(string path,out long stamp);
        [UnmanagedFunctionPointer(CallingConvention.Winapi,CharSet=CharSet.Unicode)]
        private delegate IntPtr Extract(string path,int index,int source);
        private delegate void ReleaseImage(IntPtr handle,int bitmap);
        private static readonly Stat ReadStamp=NativeCore.Bind<Stat>("qige_icon_stamp");
        private static readonly Extract ReadHandle=NativeCore.Bind<Extract>("qige_icon_read");
        private static readonly ReleaseImage FreeHandle=NativeCore.Bind<ReleaseImage>("qige_icon_release");
        internal static bool NativeIcons {get{return ReadStamp!=null && ReadHandle!=null && FreeHandle!=null;}}

        internal struct IconResult
        {
            internal BitmapSource Image;
            internal bool Missing;
        }

        public static async Task<BitmapSource> LoadIcon(AppEntry entry,string customPng=null)
        {
            return (await ReadAsync(entry,customPng,null).ConfigureAwait(false)).Image;
        }

        internal static async Task<BitmapSource> LoadTileIcon(AppEntry entry)
        {
            return (await LoadRowIcon(entry).ConfigureAwait(false)).Image;
        }

        internal static Task<IconResult> LoadRowIcon(AppEntry entry)
        {
            var bytes=entry.IconBytes;
            return ReadAsync(entry,bytes==null ? entry.IconPng : null,bytes);
        }

        private static async Task<IconResult> ReadAsync(AppEntry entry,string customPng,byte[] bytes)
        {
            await IconWorkers.WaitAsync().ConfigureAwait(false);
            try
            {
                return await Task.Run(()=>{
                    var custom=IconContrast.Visible(bytes==null ? CustomIcons.Read(customPng) : CustomIcons.ReadBytes(bytes));
                    if(custom!=null) return new IconResult {Image=custom};
                    string path=entry.Target;
                    long stamp=0;
                    if(!entry.IsShellApp && !FileStamp(path,out stamp)) return new IconResult {Missing=true};
                    return new IconResult {Image=IconContrast.Visible(ReadIcon(path,stamp))};
                }).ConfigureAwait(false);
            }
            finally { IconWorkers.Release(); }
        }

        // Share frozen images between surfaces without retaining unused pixels.
        private static readonly Dictionary<string,Tuple<long,WeakReference<BitmapSource>>> iconRefs=
            new Dictionary<string,Tuple<long,WeakReference<BitmapSource>>>(StringComparer.OrdinalIgnoreCase);

        private static bool FileStamp(string path,out long stamp)
        {
            if(NativeIcons) return ReadStamp(path,out stamp)!=0;
            stamp=0;
            if(!File.Exists(path)) return false;
            try { stamp=File.GetLastWriteTimeUtc(path).Ticks; }
            catch(IOException) { }
            catch(UnauthorizedAccessException) { }
            catch(ArgumentException) { }
            catch(NotSupportedException) { }
            return true;
        }

        internal static BitmapSource ExecutableIcon(string path,int index=0)
        {
            long stamp=0;
            if(index==0 && !String.IsNullOrEmpty(path)) FileStamp(path,out stamp);
            return ExtractExecutable(path,index,stamp);
        }

        private static BitmapSource ExtractExecutable(string path,int index,long stamp)
        {
            if(stamp!=0)
            {
                Tuple<long,WeakReference<BitmapSource>> cached;
                BitmapSource image;
                lock(iconRefs)
                    if(iconRefs.TryGetValue(path,out cached) && stamp==cached.Item1 && cached.Item2.TryGetTarget(out image))
                        return image;
            }
            IntPtr icon;
            if(NativeIcons) icon=ReadHandle(path,index,0);
            else PrivateExtractIcons(path,index,64,64,out icon,IntPtr.Zero,1,0);
            if(icon==IntPtr.Zero) return null;
            var result=FromIcon(icon);
            if(stamp!=0)
            {
                lock(iconRefs)
                {
                    if(iconRefs.Count>=192) iconRefs.Clear();
                    iconRefs[path]=Tuple.Create(stamp,new WeakReference<BitmapSource>(result));
                }
            }
            return result;
        }

        private static BitmapSource ReadIcon(string path,long stamp)
        {
            if(path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))
            {
                var icon=IconContrast.Visible(ExtractExecutable(path,0,stamp));
                if(icon!=null) return icon;
            }
            if(NativeIcons)
            {
                var bitmap=ReadHandle(path,0,1);
                if(bitmap!=IntPtr.Zero)
                {
                    try
                    {
                        var image=Imaging.CreateBitmapSourceFromHBitmap(bitmap,IntPtr.Zero,Int32Rect.Empty,BitmapSizeOptions.FromEmptyOptions());
                        image.Freeze();
                        if(IconContrast.Visible(image)!=null) return image;
                    }
                    finally {FreeHandle(bitmap,1);}
                }
                var icon=ReadHandle(path,0,2);
                return icon==IntPtr.Zero ? null : FromIcon(icon);
            }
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
                        if(IconContrast.Visible(image)!=null) return image;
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
            return info.Icon == IntPtr.Zero ? null : FromIcon(info.Icon);
        }

        private static BitmapSource FromIcon(IntPtr icon)
        {
            try
            {
                var image = Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                image.Freeze();
                return image;
            }
            finally { if(NativeIcons) FreeHandle(icon,0); else DestroyIcon(icon); }
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern uint PrivateExtractIcons(string path, int index, int width, int height, out IntPtr icon, IntPtr iconIds, uint count, uint flags);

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
