using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace Qige
{
    // Save the original values before changing Explorer. The launcher can then
    // finish a restore even if the helper died between two native calls.
    [DataContract]
    internal sealed class TaskbarState
    {
        [DataContract]
        internal sealed class Appearance
        {
            [DataMember] internal uint Process,Thread,Key,Flags;
            [DataMember] internal byte Opacity;
            [DataMember] internal bool WasLayered;
        }

        [DataMember] internal Dictionary<long,Appearance> Windows=new Dictionary<long,Appearance>();
        [DataMember] internal bool UndoAutoHide;
        private string file;

        internal static TaskbarState Load(string path)
        {
            if(!File.Exists(path)) return new TaskbarState { file=path };
            using(var input=File.OpenRead(path))
            {
                TaskbarState saved;
                if(!ProfileStore.TryRead(input,out saved))
                    saved=(TaskbarState)new DataContractJsonSerializer(typeof(TaskbarState)).ReadObject(input);
                if(saved==null || saved.Windows==null) throw new InvalidDataException("任务栏恢复记录无效。");
                saved.file=path;
                return saved;
            }
        }

        internal void Save()
        {
            if(file==null) return;
            if(Windows.Count==0 && !UndoAutoHide) { File.Delete(file); return; }
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            string pending=file+".tmp";
            using(var output=File.Create(pending))
            {
                if(!ProfileStore.TryWrite(output,this)) new DataContractJsonSerializer(typeof(TaskbarState)).WriteObject(output,this);
                output.Flush(true);
            }
            ProfileStore.Commit(pending,file);
        }
    }

    // Let Explorer allocate the work area. Never alternate between the
    // maximized window bounds and Explorer's own taskbar reservation.
    internal sealed class TaskbarAutoHide
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct AppBarData
        {
            internal uint Size;
            internal IntPtr Window;
            internal uint Callback,Edge;
            internal int Left,Top,Right,Bottom;
            internal IntPtr Param;
        }

        private const uint GetState=4,SetState=10,AutoHide=1;
        [DllImport("shell32.dll")] private static extern IntPtr SHAppBarMessage(uint message,ref AppBarData data);

        internal static IntPtr BottomBar(System.Drawing.Rectangle screen)
        {
            const uint getAutoHideBarEx=11,bottom=3;
            var data=new AppBarData { Size=(uint)Marshal.SizeOf(typeof(AppBarData)),Edge=bottom,
                Left=screen.Left,Top=screen.Top,Right=screen.Right,Bottom=screen.Bottom };
            return SHAppBarMessage(getAutoHideBarEx,ref data);
        }

        private static uint ShellState(IntPtr window,uint? flags)
        {
            var data=new AppBarData { Size=(uint)Marshal.SizeOf(typeof(AppBarData)),
                Window=window,Param=new IntPtr((int)flags.GetValueOrDefault()) };
            return unchecked((uint)SHAppBarMessage(flags.HasValue ? SetState : GetState,ref data).ToInt64());
        }

        private readonly TaskbarState saved;
        private readonly Func<IntPtr,uint?,uint> shell;
        private bool initialized;

        internal TaskbarAutoHide(TaskbarState saved,Func<IntPtr,uint?,uint> shell=null)
        {
            this.saved=saved;
            this.shell=shell ?? ShellState;
        }

        internal void EnableOnce(IntPtr primary)
        {
            if(initialized || primary==IntPtr.Zero) return;
            initialized=true;
            uint state=shell(primary,null);
            if((state & AutoHide)!=0) return;
            saved.UndoAutoHide=true;
            saved.Save();
            shell(primary,state|AutoHide);
        }

        internal void Restore(IntPtr primary)
        {
            if(!saved.UndoAutoHide || primary==IntPtr.Zero) return;
            uint state=shell(primary,null);
            if((state & AutoHide)!=0) shell(primary,state & ~AutoHide);
            saved.UndoAutoHide=(shell(primary,null) & AutoHide)!=0;
        }
    }
}
