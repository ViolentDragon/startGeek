using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Qige
{
    // Use the two lists published by the Shell for this exact AppUserModelID.
    // Do not fall back to Qige's ID, the global Recent folder or a name match.
    internal static class TopBarRecent
    {
        private const int Limit=6;
        private const string Explorer=@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
        private const string Policies=@"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer";

        internal static void Populate(ContextMenu menu,AppEntry app,IntPtr window=default(IntPtr))
        {
            if(menu==null || menu.Items.Count==0 || app==null || String.IsNullOrWhiteSpace(app.Target)) return;
            string target=app.Target;
            if(!app.IsShellApp && !target.EndsWith(".exe",StringComparison.OrdinalIgnoreCase) &&
                !target.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase)) return;
            // The parent commands stay fixed. Only an explicit visit to this submenu
            // needs to look up an application identity and its document lists.
            var section=new MenuItem { Header="最近和常用",Tag="\uE81C" };
            var status=new MenuItem { Header="正在获取…",IsEnabled=false };
            section.Items.Add(status);
            menu.Items.Insert(0,section);
            RoutedEventHandler opened=null;
            opened=async (s,e)=>{
                section.SubmenuOpened-=opened;
                var lifetime=new CancellationTokenSource();
                var token=lifetime.Token;
                RoutedEventHandler closed=null;
                closed=(sender,args)=>{
                    menu.Closed-=closed;
                    lifetime.Cancel();
                    lifetime.Dispose();
                    section.Items.Clear();
                };
                menu.Closed+=closed;
                var recent=new List<string>();
                var frequent=new List<string>();
                try
                {
                    await DesktopShell.RunAsync(()=>Read(target,window,recent,frequent,token));
                    if(token.IsCancellationRequested || !menu.IsOpen || !menu.Items.Contains(section)) return;
                    Add(section.Items,"最近使用",target,recent);
                    Add(section.Items,"常用",target,frequent);
                    if(section.Items.Count>1) section.Items.Remove(status);
                    else status.Header="暂无最近或常用文件";
                }
                catch(Exception) { status.Header="暂时无法获取文件"; }
            };
            section.SubmenuOpened+=opened;
        }

        private static void Add(ItemCollection rows,string title,string target,List<string> files)
        {
            if(files.Count==0) return;
            rows.Add(new MenuItem { Header=title,IsEnabled=false,Focusable=false,FontSize=12 });
            foreach(string file in files)
            {
                var item=new MenuItem { Header=Path.GetFileName(file),Tag="\uE8A5" };
                item.Click+=async (s,e)=>{
                    e.Handled=true;
                    try { await DesktopShell.RunAsync(()=>Open(target,file)); }
                    catch(Exception) { } // Files and handlers can disappear while the menu is open.
                };
                rows.Add(item);
            }
        }

        private static bool Blocked(RegistryKey hive)
        {
            using(var key=hive.OpenSubKey(Policies))
                return key!=null && (Equals(key.GetValue("NoRecentDocsHistory"),1) || Equals(key.GetValue("NoRecentDocsMenu"),1));
        }

        private static void Read(string target,IntPtr window,List<string> recent,List<string> frequent,CancellationToken token)
        {
            using(var settings=Registry.CurrentUser.OpenSubKey(Explorer))
                if(settings!=null && Equals(settings.GetValue("Start_TrackDocs"),0)) return;
            if(Blocked(Registry.CurrentUser) || Blocked(Registry.LocalMachine)) return;
            string id=AppId(target,window,token);
            if(token.IsCancellationRequested || String.IsNullOrWhiteSpace(id) ||
                id.Length>128 || id.IndexOfAny(new[]{'\\','/','"',':'})>=0) return;
            var lists=(IApplicationDocumentLists)new ApplicationDocumentLists();
            try
            {
                if(lists.SetAppID(id)!=0) return;
                var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                Collect(lists,0,recent,seen,token);
                if(seen.Count<Limit) Collect(lists,1,frequent,seen,token);
            }
            finally { Release(lists); }
        }

        private static void Collect(IApplicationDocumentLists lists,int kind,List<string> files,HashSet<string> seen,CancellationToken token)
        {
            Guid array=typeof(IObjectArray).GUID,shellItem=typeof(IShellItem).GUID;
            IObjectArray items=null;
            try
            {
                uint count;
                if(token.IsCancellationRequested || lists.GetList(kind,Limit*2,ref array,out items)!=0 ||
                    items==null || items.GetCount(out count)!=0) return;
                for(uint i=0;i<count && seen.Count<Limit && !token.IsCancellationRequested;i++)
                {
                    IShellItem item=null;
                    try
                    {
                        string path;
                        // Ignore task links, URLs and virtual Shell items. Never resolve
                        // a jump-list command or invoke its arguments.
                        if(items.GetAt(i,ref shellItem,out item)!=0 || item==null ||
                            item.GetDisplayName(0x80058000,out path)!=0 || !Local(path) ||
                            AppEntry.IsLaunchFile(path) || path.EndsWith(".url",StringComparison.OrdinalIgnoreCase) ||
                            !File.Exists(path) || !seen.Add(path)) continue;
                        files.Add(path);
                    }
                    finally { Release(item); }
                }
            }
            finally { Release(items); }
        }

        private static bool Local(string path)
        {
            return path!=null && path.Length>3 && path[1]==':' && path[2]=='\\' && Char.IsLetter(path[0]) &&
                path.IndexOf(':',2)<0 && path.IndexOf('"')<0 && new DriveInfo(path.Substring(0,3)).DriveType==DriveType.Fixed;
        }

        private static string AppId(string target,IntPtr window,CancellationToken token)
        {
            if(target.StartsWith(AppEntry.ShellPrefix,StringComparison.OrdinalIgnoreCase))
                return target.Substring(AppEntry.ShellPrefix.Length);
            if(!Local(target)) return null;
            bool link=target.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase);
            if(!link && !target.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)) return null;
            Guid iid=typeof(IPropertyStore).GUID;
            IPropertyStore store=null;
            if(window!=IntPtr.Zero && SHGetPropertyStoreForWindow(window,ref iid,out store)==0)
            {
                string id=PropertyId(store);
                if(!String.IsNullOrWhiteSpace(id)) return id;
            }
            if(link && SHGetPropertyStoreFromParsingName(target,IntPtr.Zero,1,ref iid,out store)==0)
            {
                string id=PropertyId(store);
                if(!String.IsNullOrWhiteSpace(id)) return id;
            }
            if(link)
            {
                var shortcut=LauncherFiles.ReadShortcut(target,false);
                if(shortcut==null || shortcut.Arguments.Length!=0 || !Local(shortcut.Target)) return null;
                target=shortcut.Target;
            }
            return RegisteredId(target,token);
        }

        private static string PropertyId(IPropertyStore store)
        {
            var key=new PropertyKey { Format=new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"),Id=5 };
            var value=new PropVariant();
            try
            {
                return store!=null && store.GetValue(ref key,out value)==0 && value.Type==31 ?
                    Marshal.PtrToStringUni(value.Value) : null;
            }
            finally { PropVariantClear(ref value);Release(store); }
        }

        // Traditional desktop apps may only publish their identity in AppsFolder.
        // Do not guess between profiles or installations sharing an executable.
        private static string RegisteredId(string target,CancellationToken token)
        {
            object shell=null,folder=null,items=null;
            string result=null;
            try
            {
                shell=Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
                folder=Automation.Call(shell,"NameSpace","shell:AppsFolder");
                if(folder==null) return null;
                items=Automation.Call(folder,"Items");
                int count=(int)Automation.Get(items,"Count");
                for(int i=0;i<count;i++)
                {
                    if(token.IsCancellationRequested) return null;
                    object item=Automation.Call(items,"Item",i);
                    try
                    {
                        var path=Automation.Call(item,"ExtendedProperty","System.Link.TargetParsingPath") as string;
                        if(!String.Equals(path,target,StringComparison.OrdinalIgnoreCase)) continue;
                        var id=Automation.Call(item,"ExtendedProperty","System.AppUserModel.ID") as string;
                        if(String.IsNullOrWhiteSpace(id) || (result!=null && id!=result)) return null;
                        result=id;
                    }
                    finally { Release(item); }
                }
                return result;
            }
            finally { Release(items);Release(folder);Release(shell); }
        }

        private static void Open(string target,string file)
        {
            if(!Local(file) || !File.Exists(file)) return;
            if(!target.StartsWith(AppEntry.ShellPrefix,StringComparison.OrdinalIgnoreCase))
            {
                if(Local(target) && File.Exists(target)) DesktopShell.Open(target,"\""+file+"\"");
                return;
            }
            // Activate the requested packaged application even if a different
            // program is the default handler for the document's extension.
            IShellItem item=null;
            IShellItemArray array=null;
            IApplicationActivationManager manager=null;
            try
            {
                Guid iid=typeof(IShellItem).GUID;
                if(SHCreateItemFromParsingName(file,IntPtr.Zero,ref iid,out item)!=0) return;
                iid=typeof(IShellItemArray).GUID;
                if(SHCreateShellItemArrayFromShellItem(item,ref iid,out array)!=0) return;
                manager=(IApplicationActivationManager)new ApplicationActivationManager();
                uint pid;
                manager.ActivateForFile(target.Substring(AppEntry.ShellPrefix.Length),array,"open",out pid);
            }
            finally { Release(manager);Release(array);Release(item); }
        }

        private static void Release(object value)
        {
            if(value!=null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value);
        }

        [ComImport,Guid("86BEC222-30F2-47E0-9F25-60D11CD75C28")] private class ApplicationDocumentLists { }
        [ComImport,Guid("3C594F9F-9F30-47A1-979A-C9E83D3D0A06"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IApplicationDocumentLists
        {
            [PreserveSig] int SetAppID([MarshalAs(UnmanagedType.LPWStr)] string id);
            [PreserveSig] int GetList(int kind,uint limit,ref Guid iid,out IObjectArray values);
        }
        [ComImport,Guid("92CA9DCD-5622-4BBA-A805-5E9F541BD8C9"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IObjectArray
        {
            [PreserveSig] int GetCount(out uint count);
            [PreserveSig] int GetAt(uint index,ref Guid iid,out IShellItem item);
        }
        [ComImport,Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItem
        {
            void BindToHandler();
            void GetParent();
            [PreserveSig] int GetDisplayName(uint kind,[MarshalAs(UnmanagedType.LPWStr)] out string path);
        }
        [ComImport,Guid("B63EA76D-1F85-456F-A19C-48159EFA858B"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItemArray { }
        [StructLayout(LayoutKind.Sequential)] private struct PropertyKey { public Guid Format; public uint Id; }
        [StructLayout(LayoutKind.Sequential)] private struct PropVariant
        {
            public ushort Type,A,B,C;
            public IntPtr Value,Extra;
        }
        [ComImport,Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyStore
        {
            void GetCount();
            void GetAt();
            [PreserveSig] int GetValue(ref PropertyKey key,out PropVariant value);
        }
        [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropVariant value);
        [DllImport("shell32.dll")] private static extern int SHGetPropertyStoreForWindow(IntPtr window,ref Guid iid,out IPropertyStore store);
        [DllImport("shell32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        private static extern int SHGetPropertyStoreFromParsingName(string path,IntPtr context,uint flags,ref Guid iid,out IPropertyStore store);
        [DllImport("shell32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        private static extern int SHCreateItemFromParsingName(string path,IntPtr context,ref Guid iid,out IShellItem item);
        [DllImport("shell32.dll")] private static extern int SHCreateShellItemArrayFromShellItem(IShellItem item,ref Guid iid,out IShellItemArray array);
        [ComImport,Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C")] private class ApplicationActivationManager { }
        [ComImport,Guid("2E941141-7F97-4756-BA1D-9DECDE894A3D"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IApplicationActivationManager
        {
            void ActivateApplication();
            [PreserveSig] int ActivateForFile([MarshalAs(UnmanagedType.LPWStr)] string id,
                IShellItemArray items,[MarshalAs(UnmanagedType.LPWStr)] string verb,out uint pid);
        }
    }
}
