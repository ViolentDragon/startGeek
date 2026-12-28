using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Qige
{
    // Both Dock panels are non-activating popups. Use WPF capture for normal
    // dismissal, and watch for outside presses even if another window took capture.
    internal sealed class DockPopup
    {
        private readonly Popup popup;
        private readonly Border card;
        private readonly Button anchor;
        private readonly Border[] surfaces;
        private readonly DockBackdrop[] glass;
        private DockGlassEdge trayEdge;
        private DockMaterial trayMaterial;
        private readonly DispatcherTimer outside=new DispatcherTimer(DispatcherPriority.Input) { Interval=TimeSpan.FromMilliseconds(16) };
        private IntPtr foreground;
        private int buttons;
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out System.Drawing.Point point);

        internal DockPopup(Popup popup,params Border[] surfaces)
        {
            this.popup=popup;
            anchor=(Button)popup.PlacementTarget;
            card=(Border)popup.Child;
            this.surfaces=surfaces;
            glass=new DockBackdrop[surfaces.Length];
            card.PreviewKeyDown+=(s,e)=>{ if(e.Key==Key.Escape) { e.Handled=true;Close(); } };
            anchor.Unloaded+=(s,e)=>Close();
            anchor.IsVisibleChanged+=(s,e)=>{if(!anchor.IsVisible) Close();};
            outside.Tick+=(s,e)=>CheckOutside();
            popup.Opened+=(s,e)=>{
                if(!popup.IsOpen) return;
                PositionGlass();
                card.Focus();
                foreground=GetForegroundWindow();
                buttons=MouseButtons();
                outside.Start();
            };
            card.SizeChanged+=(s,e)=>card.Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(PositionGlass));
            popup.Closed+=(s,e)=>{
                outside.Stop();
                ReleaseGlass();
            };
        }

        private void ReleaseGlass()
        {
            if(trayEdge!=null) trayEdge.Dispose();
            for(int i=0;i<glass.Length;i++)
                if(glass[i]!=null) { glass[i].Dispose();glass[i]=null; }
        }

        internal void SetTrayMaterial(DockMaterial material,DockGlassEdge edge)
        {
            trayMaterial=material;
            trayEdge=edge;
            if(material!=DockMaterial.Glass) ReleaseGlass();
            DesktopDock.StylePlate(card,material,false);
            PositionGlass();
        }

        private static int MouseButtons()
        {
            return (GetAsyncKeyState(1)<0 ? 1 : 0) | (GetAsyncKeyState(2)<0 ? 2 : 0) | (GetAsyncKeyState(4)<0 ? 4 : 0);
        }

        private void CheckOutside()
        {
            if(!popup.IsOpen || !card.IsVisible) return;
            int current=MouseButtons();
            bool pressed=(current & ~buttons)!=0;
            buttons=current;
            System.Drawing.Point cursor;
            Point? screen=null;
            if(pressed && !card.IsMouseCaptureWithin && GetCursorPos(out cursor)) screen=new Point(cursor.X,cursor.Y);
            ObserveOutside(GetForegroundWindow(),screen);
        }

        internal void ObserveOutside(IntPtr active,Point? press)
        {
            if(!popup.IsOpen) return;
            if(active!=IntPtr.Zero && active!=foreground)
            {
                var source=PresentationSource.FromVisual(card) as HwndSource;
                if(source!=null && active!=source.Handle) { Close();return; }
                foreground=active;
            }
            if(!press.HasValue || !card.IsVisible || !anchor.IsVisible) return;
            // Hit-test only on the initial press. A slider drag may continue beyond the card.
            if(new Rect(anchor.RenderSize).Contains(anchor.PointFromScreen(press.Value))) return;
            if(card.InputHitTest(card.PointFromScreen(press.Value))==null) Close();
        }

        internal void PositionGlass()
        {
            if(trayEdge!=null && trayMaterial!=DockMaterial.Glass) return;
            if(!popup.IsOpen || !card.IsVisible || !GlassSurface.SupportsAcrylic) return;
            var source=PresentationSource.FromVisual(card) as HwndSource;
            if(source==null) return;
            for(int i=0;i<surfaces.Length;i++)
            {
                var surface=surfaces[i];
                if(!surface.IsVisible || surface.ActualWidth<=0 || surface.ActualHeight<=0)
                {
                    if(glass[i]!=null) glass[i].Hide();
                    continue;
                }
                var a=surface.PointToScreen(new Point());
                var b=surface.PointToScreen(new Point(surface.ActualWidth,surface.ActualHeight));
                var bounds=new Int32Rect((int)a.X,(int)a.Y,(int)Math.Round(b.X-a.X),(int)Math.Round(b.Y-a.Y));
                if(glass[i]==null) glass[i]=new DockBackdrop();
                double scale=bounds.Width/surface.ActualWidth;
                int radius=(int)Math.Round(scale*surface.CornerRadius.TopLeft);
                bool applied=glass[i].Show(source.Handle,bounds,radius);
                if(trayEdge!=null)
                {
                    DesktopDock.StylePlate(card,trayMaterial,applied);
                    if(applied)
                    {
                        trayEdge.SetPlate(bounds,radius,scale);
                        trayEdge.Refresh(source.Handle);
                    }
                    else trayEdge.Dispose();
                }
            }
        }

        internal void Close() { outside.Stop();popup.IsOpen=false; }
    }
}
