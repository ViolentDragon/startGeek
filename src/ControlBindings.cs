using System;
using System.Runtime.InteropServices;

namespace Qige
{
    internal static class ControlBindings
    {
        [StructLayout(LayoutKind.Sequential)]
        internal struct Letters
        {
            internal uint Enabled;
            internal int Selected,Columns;
            internal uint Dirty;
        }
        internal enum LetterEvent { Availability, Resize, Selection, Click, Color }
        internal delegate int Alphabet(ref Letters state,int filter,LetterEvent action,uint value,double height);
        internal static readonly Alphabet Letter=NativeCore.Bind<Alphabet>("qige_alphabet");

        private delegate int Children(int pins,uint hidden,[Out] int[] items,int count);
        private static readonly Children Build=NativeCore.Bind<Children>("qige_dock_nodes");
        internal const int Tray=-1,Quick=-2,Running=-3;
        internal static int DockNodes(int pins,DockSettings options,out int[] nodes)
        {
            nodes=new int[pins+3];
            uint hidden=(options.HideSystemTray ? 1u : 0)|(options.HideQuickSettings ? 2u : 0)|(options.HideOpenApps ? 4u : 0);
            if(Build!=null) return Build(pins,hidden,nodes,nodes.Length);
            int i=0;
            for(;i<pins;i++) nodes[i]=i;
            if(!options.HideSystemTray) nodes[i++]=Tray;
            if(!options.HideQuickSettings) nodes[i++]=Quick;
            if(!options.HideOpenApps) nodes[i++]=Running;
            return i;
        }
        private delegate int Click(int drag,int open,int anchor);
        private static readonly Click Press=NativeCore.Bind<Click>("qige_dock_click");
        internal static int DockClick(bool drag,int open,int anchor)
        {
            return Press!=null ? Press(drag ? 1 : 0,open,anchor) : drag ? 0 : 8|(open & ~anchor & 7);
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct Island {internal int Attached,Header,Rotation,Radius,Parked,Shoulders;}
        private delegate void Arrange(out Island state,int edge,int expanded,int side);
        private static readonly Arrange Place=NativeCore.Bind<Arrange>("qige_island_controls");
        internal static Island Layout(bool edge,bool expanded,int side)
        {
            Island state;
            if(Place!=null) Place(out state,edge ? 1 : 0,expanded ? 1 : 0,side);
            else
            {
                bool parked=edge && !expanded;
                int attachment=parked || (!edge && side<0) ? -1 : side<0 ? 1 : side;
                state=new Island {Parked=parked ? 1 : 0,Attached=attachment,Header=side==3 ? 3 : 1,
                    Rotation=side==0 ? -90 : side==2 ? 90 : side==3 ? 180 : 0,
                    Radius=!expanded ? 24 : attachment>=0 ? 28 : 30,
                    Shoulders=expanded && (attachment==1 || attachment==3) ? 1 : 0};
            }
            return state;
        }
        internal const int ResetDrag=1,Update=2,Refresh=4,CancelRead=8,CancelUsb=16;
        private delegate int Transition(int current,int expand,int usb);
        private static readonly Transition Expand=NativeCore.Bind<Transition>("qige_island_expand");
        internal static int Change(bool current,bool expand,bool usb)
        {
            if(Expand!=null) return Expand(current ? 1 : 0,expand ? 1 : 0,usb ? 1 : 0);
            if(current==expand) return expand ? 0 : ResetDrag;
            return expand ? Update|Refresh|(2<<8) : ResetDrag|Update|CancelRead|(usb ? CancelUsb : 0)|(6<<8);
        }
        internal enum Surface { Panel, Library, Island }
        internal enum Command {
            None, SettingsButton, CloseButton, PrevPage, NextPage, EmptyAction, ClearButton,
            ClearFilter, SelectEntries, ManageGroups, EditEntry, MoveEntries, RemoveEntry,
            ScanFolder, AddFile, ImportMenu, IslandToggle, NotificationAccess, ClearNotices,
            OpenPhone, SystemNotifications, OpenIslandPrompt
        }
        [UnmanagedFunctionPointer(CallingConvention.Winapi,CharSet=CharSet.Unicode)]
        private delegate Command Route(Surface surface,string name,int length,int selected);
        private static readonly Route Dispatch=NativeCore.Bind<Route>("qige_button");
        internal static Command Button(Surface surface,string name,int selected)
        {
            if(String.IsNullOrEmpty(name)) return Command.None;
            if(Dispatch!=null) return Dispatch(surface,name,name.Length,selected);
            Command action;
            if(!Enum.TryParse(name,out action) || action.ToString()!=name) return Command.None;
            var expected=action<=Command.ClearButton ? Surface.Panel :
                action<=Command.ImportMenu ? Surface.Library : Surface.Island;
            if(expected!=surface || (action==Command.EditEntry && selected!=1) ||
                ((action==Command.MoveEntries || action==Command.RemoveEntry) && selected<1)) return Command.None;
            return action;
        }
        private delegate int Panel(int top,int last,int search,int filtered);
        private static readonly Panel Navigation=NativeCore.Bind<Panel>("qige_panel_controls");
        internal static int PanelControls(int top,int last,bool search,bool filtered)
        {
            if(Navigation!=null) return Navigation(top,last,search ? 1 : 0,filtered ? 1 : 0);
            return (last>0 || filtered ? 1 : 0) | (search ? last>0 ? 2 : 4 : 0) |
                (top>0 ? 8 : 0) | (top<last ? 16 : 0);
        }
        internal static bool Native {get{return Letter!=null && Build!=null && Press!=null && Place!=null &&
            Expand!=null && Dispatch!=null && Navigation!=null;}}
    }
}
