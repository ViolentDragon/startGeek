using System;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Markup;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Qige
{
    // The Dock handles presses on its own tiles and watches for outside presses.
    // Capturing the mouse here would swallow the first click on the other tile.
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
        private bool anchorPressed;
        internal FrameworkElement Flyout { get; set; }
        internal Action Dismissed { get; set; }
        internal bool KeepOpenOnFocusChange { get; set; }
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out System.Drawing.Point point);

        internal static Border LoadQuickSurface(string resource)
        {
            var assembly=Assembly.GetExecutingAssembly();
            Border card;
            using(var stream=assembly.GetManifestResourceStream(resource))
                card=(Border)XamlReader.Load(stream);
            AddQuickGlass(card);
            return card;
        }

        internal static void AddQuickGlass(Border card)
        {
            using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("QuickGlass.xaml"))
                card.Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Load(stream));
        }

        internal DockPopup(Popup popup,params Border[] surfaces)
        {
            this.popup=popup;
            anchor=(Button)popup.PlacementTarget;
            card=popup.Child as Border ?? surfaces[0];
            this.surfaces=surfaces;
            glass=new DockBackdrop[surfaces.Length];
            card.PreviewKeyDown+=(s,e)=>{ if(e.Key==Key.Escape) { e.Handled=true;Close(); } };
            // WPF can dismiss a captured popup on down, before the same press
            // produces a Click on its anchor. Remember the press across dismissal.
            Mouse.AddPreviewMouseDownOutsideCapturedElementHandler(popup,(s,e)=>{
                if(e.ChangedButton==MouseButton.Left && popup.IsOpen && OverAnchor(e.GetPosition(anchor)))
                    anchorPressed=true;
            });
            anchor.PreviewMouseDown+=(s,e)=>{
                if(e.ChangedButton==MouseButton.Left && popup.IsOpen) anchorPressed=true;
            };
            anchor.Unloaded+=(s,e)=>Close();
            anchor.IsVisibleChanged+=(s,e)=>{if(!anchor.IsVisible) Close();};
            outside.Tick+=(s,e)=>CheckOutside();
            popup.Opened+=(s,e)=>{
                if(!popup.IsOpen) return;
                anchorPressed=false;
                PositionGlass();
                card.Focus();
                foreground=GetForegroundWindow();
                buttons=MouseButtons();
                outside.Start();
            };
            card.SizeChanged+=(s,e)=>card.Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(PositionGlass));
            popup.Closed+=(s,e)=>{
                if(popup.IsOpen) return;
                // A fade can finish during an unrelated, later press.
                if(popup.PopupAnimation==PopupAnimation.None && Mouse.LeftButton==MouseButtonState.Pressed &&
                    OverAnchor(Mouse.GetPosition(anchor)))
                    anchorPressed=true;
                if(!anchorPressed) outside.Stop();
                ReleaseGlass();
            };
        }

        private bool OverAnchor(Point point)
        {
            return anchor.IsVisible && (new Rect(anchor.RenderSize).Contains(point) || anchor.InputHitTest(point)!=null);
        }

        internal bool BeginToggle()
        {
            if(!popup.IsOpen && !anchorPressed) return anchor.IsVisible;
            anchorPressed=false;
            Close();
            return false;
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
            // A drag off the button may never deliver a Click. Do not suppress
            // the next independent press, even if this popup has already closed.
            int current=MouseButtons();
            if(anchorPressed && !anchor.IsMouseCaptureWithin && (current & 1)==0) anchorPressed=false;
            if(!popup.IsOpen)
            {
                if(!anchorPressed) outside.Stop();
                return;
            }
            if(!card.IsVisible) return;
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
            if(Flyout!=null && Flyout.IsVisible)
            {
                var child=PresentationSource.FromVisual(Flyout) as HwndSource;
                if(child!=null && active==child.Handle) foreground=active;
                if(child!=null && press.HasValue && Flyout.InputHitTest(Flyout.PointFromScreen(press.Value))!=null) return;
            }
            if(active!=IntPtr.Zero && active!=foreground)
            {
                var source=PresentationSource.FromVisual(card) as HwndSource;
                if(!KeepOpenOnFocusChange && source!=null && active!=source.Handle) { Close();return; }
                foreground=active;
            }
            if(!press.HasValue || !card.IsVisible || !anchor.IsVisible) return;
            // Hit-test only on the initial press. A slider drag may continue beyond the card.
            if(OverAnchor(anchor.PointFromScreen(press.Value)))
            {
                anchorPressed=true;
                return;
            }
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

        internal void Close()
        {
            if(!popup.IsOpen) return;
            popup.IsOpen=false;
            // The Dock starts lowering immediately, before a fading HWND is destroyed.
            if(Dismissed!=null) Dismissed();
        }
    }
}
