using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Qige
{
    internal static partial class DockWindows
    {
        [StructLayout(LayoutKind.Sequential)]
        internal struct WindowItem
        {
            internal IntPtr Handle;
            internal uint Owner,Process;
            internal int Visible,CheckOwner;
        }
        internal delegate int Snapshot(uint own,IntPtr recent,int background,[Out] WindowItem[] items,int capacity);
        [UnmanagedFunctionPointer(CallingConvention.Winapi,CharSet=CharSet.Unicode)]
        internal delegate int Identity(uint pid,long cached,int packageOnly,out long created,
            [Out] char[] text,int capacity,out int packageSize);
        internal static readonly Snapshot NativeWindows=NativeCore.Bind<Snapshot>("qige_windows");
        internal static readonly Identity NativeIdentity=NativeCore.Bind<Identity>("qige_identity");

        // Dock and top bar can sample concurrently. Keep small per-worker buffers,
        // never retain paths or allocate a managed Process per sampled window.
        [ThreadStatic] private static WindowItem[] windowItems;
        [ThreadStatic] private static char[] identityText;

        private static IEnumerable<WindowItem> WindowSnapshot(IslandNotice recent,bool background)
        {
            if(NativeWindows!=null)
            {
                if(windowItems==null) windowItems=new WindowItem[64];
                for(int attempt=0;attempt<3;attempt++)
                {
                    var items=windowItems;
                    int count=NativeWindows(CurrentPid,recent==null ? IntPtr.Zero : recent.TargetWindow,
                        background ? 1 : 0,items,items.Length);
                    if(count<0 || count>65536) break;
                    if(count>items.Length) { windowItems=new WindowItem[count+16]; continue; }
                    for(int i=0;i<count;i++)
                    {
                        var item=items[i];
                        if(item.CheckOwner==0 || (recent!=null && IslandNoticeActions.OwnsWindow(recent)))
                            yield return item;
                    }
                    if(items.Length>512) windowItems=null;
                    yield break;
                }
            }
            var fallback=new List<WindowItem>();
            EnumWindows((window,state)=>{
                uint owner;
                GetWindowThreadProcessId(window,out owner);
                if(owner==0 || owner==CurrentPid) return true;
                bool visible=IsWindowVisible(window);
                if(visible ? !IsIsolatedAppWindow(window,recent) : !background || GetWindowTextLength(window)==0)
                    return true;
                uint pid=visible ? ContentProcess(window,owner) : owner;
                if(pid!=CurrentPid)
                    fallback.Add(new WindowItem { Handle=window,Owner=owner,Process=pid,Visible=visible?1:0 });
                return true;
            },IntPtr.Zero);
            foreach(var item in fallback) yield return item;
        }

        private static AppEntry NativeEntry(uint id,List<DockApplication> previous,out DateTime started,
            out string shell,ISet<string> onlyPackages)
        {
            shell=null;
            started=default(DateTime);
            DockApplication cached=null;
            long known=0;
            if(previous!=null)
                foreach(var app in previous)
                {
                    bool frame=app.ContentProcess!=0;
                    if((frame ? app.ContentProcess : app.Window.TargetProcess)!=id) continue;
                    var time=frame ? app.ContentStarted : app.Window.TargetProcessStarted;
                    if(time.Year>1601) { known=time.ToFileTime(); cached=app; }
                    break;
                }
            if(identityText==null) identityText=new char[256+512];
            char[] buffer=identityText;
            long created;
            int package;
            int length=NativeIdentity(id,known,onlyPackages==null?0:1,out created,buffer,buffer.Length,out package);
            if(length==-2)
            {
                buffer=new char[256+32768];
                length=NativeIdentity(id,known,onlyPackages==null?0:1,out created,buffer,buffer.Length,out package);
            }
            if(length<0) return null;
            started=DateTime.FromFileTime(created);
            if(length==0)
            {
                if(cached==null || created!=known) return null;
                shell=cached.ShellTarget;
                return cached.Entry;
            }
            if(package>0) shell=AppEntry.ShellPrefix+new string(buffer,0,package);
            if(onlyPackages!=null && (shell==null || !onlyPackages.Contains(shell))) return null;
            return EntryForPath(new string(buffer,256,length));
        }
    }
}
