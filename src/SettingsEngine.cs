using System;
using System.Runtime.InteropServices;

namespace Qige
{
    internal static class SettingsEngine
    {
        [StructLayout(LayoutKind.Sequential)]
        internal struct Dock
        {
            internal int Scale,Material,Alignment,Offset,Opacity,Length,Hover,Duration;
        }

        internal enum Page { Library, Options, Island, Dock, Appearance, Cursor, About }
        [Flags] internal enum Action
        {
            Apply=1, Cursor=2, Index=4, Pins=8, EndPreview=16, Rebind=32, Schedule=64,
            Usb=128, Reset=256, MissingGif=512, InvalidInstance=1024, Backdrop=2048
        }
        [StructLayout(LayoutKind.Sequential)]
        internal struct Draft
        {
            internal int Original,Current,Events;
            internal uint OldKey,Key,OldModifiers,Modifiers;
            internal Action Plan(Page page)
            {
                if(Native!=null) return Native(ref this,page);
                return Managed(page);
            }
            internal Action Managed(Page page)
            {
                int changes=Current^Original;
                bool login=(Events&2)!=0, schedule=login && (changes&1)!=0;
                bool hotkey=Key!=OldKey || Modifiers!=OldModifiers;
                bool options=schedule || hotkey || (changes&2)!=0 || (Events&4)!=0;
                bool pending=options || (changes&12)!=0 || (Events&1)!=0;
                Action result=0;
                if(pending || (page!=Page.About && page!=Page.Cursor)) result|=Action.Apply;
                if(page==Page.Cursor) result|=Action.Cursor;
                if(page==Page.Options) result|=Action.Index;
                if(page!=Page.Library && page!=Page.Cursor) result|=Action.Backdrop;
                if(page==Page.Dock && (Events&64)!=0) result|=Action.Pins;
                if(page!=Page.Island) result|=Action.EndPreview;
                if(hotkey) result|=Action.Rebind;
                if(schedule || (login && (Current&1)!=0 && hotkey)) result|=Action.Schedule;
                if((changes&4)!=0) result|=Action.Usb;
                if(options || (Events&16)!=0) result|=Action.Reset;
                if((Events&8)!=0) result|=Action.MissingGif;
                if((Events&36)==36) result|=Action.InvalidInstance;
                return result;
            }
        }

        internal delegate void Normalize(ref Dock dock);
        internal delegate Action Transition(ref Draft draft,Page page);
        internal delegate int Selection(int count,int selected);
        internal static readonly Transition Native=NativeCore.Bind<Transition>("qige_settings");
        internal static readonly Normalize NormalizeDock=NativeCore.Bind<Normalize>("qige_dock_settings");
        internal static readonly Selection Select=NativeCore.Bind<Selection>("qige_selection");
    }
}
