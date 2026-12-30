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
        [StructLayout(LayoutKind.Sequential)]
        internal struct Appearance { internal int Fit,Opacity,Transparency,Theme; }
        internal delegate void AppearanceBinding(ref Appearance controls);
        internal delegate int ReadTheme();
        internal static readonly AppearanceBinding BindAppearance=NativeCore.Bind<AppearanceBinding>("qige_appearance_controls");
        internal static readonly ReadTheme DarkApps=NativeCore.Bind<ReadTheme>("qige_dark_apps");
        internal const int DockOnly=128, FullEditor=256;
        internal delegate int PageBinding(int page,int reason,int ready);
        internal delegate int SizeBinding(double width,double height);
        internal static readonly PageBinding Bind=NativeCore.Bind<PageBinding>("qige_bind_page");
        internal static readonly SizeBinding Resize=NativeCore.Bind<SizeBinding>("qige_settings_size");
        internal static int PageMask(int page,bool requireAll,bool ready)
        {
            if(Bind!=null) return Bind(page,requireAll ? 1 : 0,ready ? 1 : 0);
            return (1<<page) | (ready ? 0 : !requireAll && page==(int)Page.Dock ? DockOnly : FullEditor);
        }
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
        internal delegate int Columns(double window,double viewport);
        internal static readonly Columns GridColumns=NativeCore.Bind<Columns>("qige_dock_columns");
        internal static int DockColumns(double window,double viewport)
        {
            if(GridColumns!=null) return GridColumns(window,viewport);
            return Math.Max(1,(int)(((viewport>0 ? viewport : window-300)-18)/84));
        }
        internal static readonly Transition Native=NativeCore.Bind<Transition>("qige_settings");
        internal static readonly Normalize NormalizeDock=NativeCore.Bind<Normalize>("qige_dock_settings");
        internal static readonly Selection Select=NativeCore.Bind<Selection>("qige_selection");
    }
}
