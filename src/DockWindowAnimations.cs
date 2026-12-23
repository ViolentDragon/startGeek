using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Qige
{
    // Lume owns all window lifecycle events and animation frames. This class
    // publishes the Dock's actual screen coordinates after WPF finishes layout.
    internal sealed class DockWindowAnimations : IDisposable
    {
        internal readonly Dictionary<string,Image> Icons=new Dictionary<string,Image>(StringComparer.OrdinalIgnoreCase);
        private readonly DockGenie genie=new DockGenie();
        private readonly Dispatcher dispatcher=Dispatcher.CurrentDispatcher;
        private Window dock;
        private DockSettings settings;
        private IEnumerable<DockApplication> running=new DockApplication[0];
        private string options,lastLayout;
        private bool queued,disposed;

        internal void Attach(Window window)
        {
            dock=window;
            Icons.Clear();
            running=new DockApplication[0];
            QueueLayout();
        }

        internal void Sync(IEnumerable<DockApplication> windows)
        {
            running=windows;
            QueueLayout();
        }

        internal static string Options(DockSettings value)
        {
            if (value.DisableGenie) return null;
            // The native player handles minimize separately. Never shrink a destroyed window
            // into the Dock, even when an older settings file enabled close animations.
            return String.Format(CultureInfo.InvariantCulture,"C {0} {1} {1} 0",value.AnimationDuration,
                value.DisableOpenAnimation ? 0 : 1);
        }

        internal void Configure(DockSettings value)
        {
            if (disposed) return;
            if (settings==null) SystemParameters.StaticPropertyChanged+=SystemChanged;
            settings=value;
            var next=SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast ? Options(value) : null;
            if (options==next) return;
            options=next;
            lastLayout=null;
            if (options==null) genie.Update(null,null);
            else QueueLayout();
        }

        private void SystemChanged(object sender,System.ComponentModel.PropertyChangedEventArgs args)
        {
            if (args.PropertyName=="ClientAreaAnimation" || args.PropertyName=="HighContrast" ||
                args.PropertyName=="WorkArea" || String.IsNullOrEmpty(args.PropertyName) ||
                args.PropertyName.StartsWith("VirtualScreen",StringComparison.Ordinal))
                dispatcher.BeginInvoke(new Action(()=>{
                    if (disposed) return;
                    lastLayout=null;
                    Configure(settings);
                    QueueLayout();
                }));
        }

        internal void QueueLayout()
        {
            if (queued || disposed || options==null) return;
            queued=true;
            dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{
                queued=false;
                if (disposed || options==null) return;
                string layout=Layout();
                if (layout==lastLayout) return;
                genie.Update(lastLayout=layout,options);
            }));
        }

        // Lume dock_slots::ProgramKey is FNV-1a over lower-case UTF-16 code units.
        internal static ulong ProgramKey(string path)
        {
            if (String.IsNullOrEmpty(path)) return 0;
            ulong hash=1469598103934665603UL;
            foreach (char c in path.Replace('/','\\').ToLowerInvariant())
                hash=unchecked((hash^c)*1099511628211UL);
            return hash==0 ? 1 : hash;
        }

        private static ulong HandleKey(IntPtr handle)
        {
            return IntPtr.Size==4 ? unchecked((uint)handle.ToInt32()) : unchecked((ulong)handle.ToInt64());
        }

        private string Bounds(Image icon)
        {
            // An Image without a decoded bitmap has a zero-sized content box.
            // Its artwork grid already occupies the final slot, including DPI and hover.
            var target=icon.Parent as Grid ?? (FrameworkElement)icon;
            if (dock==null || !dock.IsVisible || !target.IsVisible || target.ActualWidth<=0 || target.ActualHeight<=0 ||
                PresentationSource.FromVisual(target)==null) return null;
            var start=target.PointToScreen(new Point());
            var end=target.PointToScreen(new Point(target.ActualWidth,target.ActualHeight));
            var center=dock.PointFromScreen(new Point((start.X+end.X)/2,(start.Y+end.Y)/2));
            if (center.X<0 || center.Y<0 || center.X>=dock.ActualWidth || center.Y>=dock.ActualHeight) return null;
            return String.Format(CultureInfo.InvariantCulture," {0} {1} {2} {3}",
                Math.Round(start.X),Math.Round(start.Y),Math.Round(end.X),Math.Round(end.Y));
        }

        internal string Layout()
        {
            if (dock==null || !dock.IsVisible) return "D 0";
            var data=new StringBuilder("D ");
            data.Append(unchecked((int)new WindowInteropHelper(dock).Handle.ToInt64()).ToString(CultureInfo.InvariantCulture));
            var visible=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in Icons)
            {
                var bounds=Bounds(pair.Value);
                if (bounds==null) continue;
                visible[pair.Key]=bounds;
                data.Append(" 2 ").Append(ProgramKey(pair.Key).ToString(CultureInfo.InvariantCulture)).Append(bounds);
            }
            foreach (var app in running)
            {
                string bounds;
                if (!visible.TryGetValue(app.Entry.Target,out bounds) &&
                    (app.ShellTarget==null || !visible.TryGetValue(app.ShellTarget,out bounds))) continue;
                foreach (var handle in app.Handles)
                    data.Append(" 1 ").Append(HandleKey(handle).ToString(CultureInfo.InvariantCulture)).Append(bounds);
            }
            return data.ToString();
        }

        internal void Activate(string path,IntPtr handle)
        {
            if (disposed || options==null) return;
            Image image;
            var bounds=Icons.TryGetValue(path,out image) ? Bounds(image) : null;
            if (bounds==null) return;
            // A click supplies a single-use destination. The player waits for the
            // real window event even if a process takes several seconds to start.
            var click=String.Format(CultureInfo.InvariantCulture,"A {0} {1}",ProgramKey(path),HandleKey(handle))+bounds;
            genie.Update(lastLayout=Layout(),options,click);
        }

        public void Dispose()
        {
            disposed=true;
            SystemParameters.StaticPropertyChanged-=SystemChanged;
            genie.Dispose();
        }
    }
}
