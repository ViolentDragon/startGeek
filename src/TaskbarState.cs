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

        [DataContract]
        internal sealed class Reservation
        {
            [DataMember] internal long Handle;
            [DataMember] internal int Left,Top,Right,Bottom,Edge,Before;
        }

        [DataMember] internal Dictionary<long,Appearance> Windows=new Dictionary<long,Appearance>();
        [DataMember] internal List<Reservation> WorkAreas=new List<Reservation>();
        [DataMember] internal bool RestoreAutoHide;
        // Older helpers enabled ABS_AUTOHIDE instead. Honor interrupted older sessions.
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
                if(saved.WorkAreas==null) saved.WorkAreas=new List<Reservation>();
                saved.WorkAreas.RemoveAll(item=>item==null || item.Edge<0 || item.Edge>3 ||
                    item.Handle==0 || item.Left>=item.Right || item.Top>=item.Bottom);
                saved.file=path;
                return saved;
            }
        }

        internal void Save()
        {
            if(file==null) return;
            if(Windows.Count==0 && WorkAreas.Count==0 && !UndoAutoHide && !RestoreAutoHide)
            {
                File.Delete(file);
                return;
            }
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

    // Custom frames reserve an activation strip whenever Explorer advertises
    // auto-hide, even if its work area already spans the monitor.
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

        internal void DisableOnce(IntPtr primary)
        {
            if(initialized || primary==IntPtr.Zero) return;
            initialized=true;
            uint state=shell(primary,null);
            if((state & AutoHide)==0) return;
            saved.RestoreAutoHide=!saved.UndoAutoHide;
            saved.Save();
            shell(primary,state & ~AutoHide);
        }

        internal void Restore(IntPtr primary)
        {
            if((!saved.RestoreAutoHide && !saved.UndoAutoHide) || primary==IntPtr.Zero) return;
            uint state=shell(primary,null);
            uint original=saved.RestoreAutoHide ? state|AutoHide : state & ~AutoHide;
            if(state!=original) shell(primary,original);
            if((shell(primary,null) & AutoHide)==(original & AutoHide))
                saved.RestoreAutoHide=saved.UndoAutoHide=false;
        }
    }
}
