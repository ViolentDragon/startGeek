using System;
using System.Runtime.InteropServices;

namespace Qige
{
    internal static class PanelEngine
    {
        internal enum Phase { Done, Show, Dock, Island, Update, Reserve }
        internal enum Command {
            None, Consume, CancelDrag, Settings, Backspace, Delete, Paste, ClearLetter, ClearSearch,
            Hide, Add, Search, Launch, LeaveEditor, PageDown, PageUp, Left, Right, Up, Down
        }
        [Flags] internal enum Focus {
            Grid=1, Editor=2, Results=4, Button=8, Query=16, Search=32, Filter=64, Empty=128,
            Repeat=256, Drag=512, Composing=1024
        }
        [StructLayout(LayoutKind.Sequential)]
        internal struct Panel
        {
            internal int Mode,Flags,GroupRow,SearchRow,GroupInset,SearchStart,SearchEnd,StatusEnd,Visible;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct Viewport
        {
            internal double Width,Height,RowHeight;
            internal int Count,Top,Columns,Rows,Last,Page,Pages,First,Visible;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct Bar
        {
            internal double Length,App,Status,Input,Performance,Alerts,Clock,Time,Running,Weather,News,Near,Far;
            internal int Vertical,Align,Date,ShowPerformance,ShowClock;
            internal double Slot,StatusAt,InputAt,CountersAt,AlertAt,ClockAt,WeatherAt,NewsAt,DateSpace,WeatherSpace,NewsSpace;
        }

        internal delegate Phase StartupStep(int show,int workArea,int phase);
        internal delegate Command Route(int key,int modifiers,Focus focus);
        internal delegate void PlacePanel(ref Panel panel);
        internal delegate void PlaceBar(ref Bar bar);
        internal delegate void MeasureGrid(ref Viewport viewport);
        internal delegate int PinyinInitial(ushort first);
        internal delegate int FilterLetters([In]byte[] initials,int count,int selected,[Out]int[] output,out uint available);
        internal static readonly StartupStep Startup=NativeCore.Bind<StartupStep>("qige_startup");
        internal static readonly Route Key=NativeCore.Bind<Route>("qige_key");
        internal static readonly PlacePanel Layout=NativeCore.Bind<PlacePanel>("qige_panel");
        internal static readonly PlaceBar Strip=NativeCore.Bind<PlaceBar>("qige_bar");
        internal static readonly MeasureGrid Grid=NativeCore.Bind<MeasureGrid>("qige_viewport");
        internal static readonly PinyinInitial Pinyin=NativeCore.Bind<PinyinInitial>("qige_pinyin");
        internal static readonly FilterLetters Initials=NativeCore.Bind<FilterLetters>("qige_initials");

        internal static Phase Next(bool show,bool workArea,int step)
        {
            if(Startup!=null) return Startup(show ? 1 : 0,workArea ? 1 : 0,step);
            if(step<0) return Phase.Done;
            if(!show) return step==0 ? Phase.Island : step==1 ? Phase.Dock : step==2 ? Phase.Update : Phase.Done;
            if(workArea)
            {
                if(step==0) return Phase.Reserve;
                step--;
            }
            return step==0 ? Phase.Show : step==1 ? Phase.Island : step==2 ? Phase.Dock :
                step==3 ? Phase.Update : Phase.Done;
        }
    }
}
