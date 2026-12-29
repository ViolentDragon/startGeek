using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Qige;

// The WPF process must start on a new, non-input desktop. Never fall back to the default desktop.
class CursorTest
{
    [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern IntPtr CreateDesktop(string name,IntPtr device,IntPtr mode,uint flags,uint access,IntPtr sa);
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct Startup
    {
        public int cb; public string reserved,desktop,title;
        public int x,y,w,h,cx,cy,fill,flags; public short show,reserved2;
        public IntPtr reserved3,input,output,error;
    }
    [StructLayout(LayoutKind.Sequential)] struct ProcessInfo { public IntPtr process,thread; public uint pid,tid; }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool CreateProcess(string path,StringBuilder args,IntPtr a,IntPtr b,bool inherit,uint flags,
        IntPtr env,string dir,ref Startup si,out ProcessInfo pi);
    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr h,uint timeout);
    [DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(IntPtr h,out uint exit);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetThreadDesktop(uint id);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]
    static extern bool GetUserObjectInformation(IntPtr handle,int index,StringBuilder name,int length,out int needed);
    [DllImport("user32.dll")] static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [StructLayout(LayoutKind.Sequential)]
    struct IconInfo { public int icon,x,y; public IntPtr mask,color; }
    [DllImport("user32.dll")] static extern bool GetIconInfo(IntPtr cursor,out IconInfo info);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr bitmap);

    static int VerifyHotspot(string file)
    {
        using(var handle=CursorSample.Load(file))
        {
            IconInfo info;
            if(!GetIconInfo(handle.DangerousGetHandle(),out info)) throw new Exception("Cannot read cursor hotspot "+file);
            try
            {
                var image=System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(handle.DangerousGetHandle(),
                    Int32Rect.Empty,BitmapSizeOptions.FromEmptyOptions());
                if(info.x<0 || info.y<0 || info.x>=image.PixelWidth || info.y>=image.PixelHeight)
                    throw new Exception("Invalid hotspot "+file);
                return info.x;
            }
            finally
            {
                if(info.mask!=IntPtr.Zero) DeleteObject(info.mask);
                if(info.color!=IntPtr.Zero) DeleteObject(info.color);
            }
        }
    }

    [STAThread] static int Main(string[] args)
    {
        string path=Assembly.GetExecutingAssembly().Location;
        string dir=Path.GetDirectoryName(path), log=Path.Combine(dir,"cursors.log");
        if(args.Length==1 && args[0].StartsWith("QigeCursorTest"))
        {
            using(var writer=File.CreateText(log))
            {
                writer.AutoFlush=true; Console.SetOut(writer);
                try
                {
                    var actual=new StringBuilder(128);
                    int bytes;
                    Expect(GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()),2,actual,256,out bytes) &&
                        actual.ToString()==args[0],"private desktop");
                    string id=@"Software\QigeCursorTest"+Guid.NewGuid().ToString("N");
                    using(var registry=Registry.CurrentUser.CreateSubKey(id))
                    {
                        try { Check(dir,registry); }
                        finally { Registry.CurrentUser.DeleteSubKeyTree(id); }
                    }
                    return 0;
                }
                catch(Exception ex) { Console.WriteLine(ex); return 1; }
            }
        }
        string name="QigeCursorTest"+Guid.NewGuid().ToString("N");
        var desktop=CreateDesktop(name,IntPtr.Zero,IntPtr.Zero,0,0x01ff,IntPtr.Zero);
        if(desktop==IntPtr.Zero) { Console.WriteLine(new Win32Exception()); return 2; }
        try
        {
            var si=new Startup{cb=Marshal.SizeOf(typeof(Startup)),desktop=name};
            ProcessInfo pi;
            if(!CreateProcess(path,new StringBuilder("\""+path+"\" "+name),IntPtr.Zero,IntPtr.Zero,false,
                0x08000000,IntPtr.Zero,dir,ref si,out pi)) { Console.WriteLine(new Win32Exception()); return 2; }
            CloseHandle(pi.thread);
            try
            {
                if(WaitForSingleObject(pi.process,45000)!=0) return 3;
                uint result;
                if(!GetExitCodeProcess(pi.process,out result)) return 4;
                if(File.Exists(log)) Console.WriteLine(File.ReadAllText(log));
                return (int)result;
            }
            finally { CloseHandle(pi.process); }
        }
        finally { CloseDesktop(desktop); }
    }

    static void Expect(bool ok,string text)
    {
        if(!ok) throw new Exception(text);
        Console.WriteLine("PASS "+text);
    }

    static void Capture(Window window,string name)
    {
        window.UpdateLayout();
        var root=(FrameworkElement)window.Content;
        var image=new RenderTargetBitmap((int)root.ActualWidth,(int)root.ActualHeight,96,96,PixelFormats.Pbgra32);
        image.Render(root);
        var encoder=new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using(var stream=File.Create(name+".png")) encoder.Save(stream);
    }

    static void Check(string dir,RegistryKey user)
    {
        int calls=0;
        bool fail=false;
        var system=new CursorSchemes(user,Path.Combine(dir,"Cursors"),()=>{
            ++calls; if(!fail) return true;
            fail=false; return false;
        });
        const string original=@"%SystemRoot%\Cursors\aero_arrow.cur";
        using(var current=user.CreateSubKey(@"Control Panel\Cursors"))
        {
            current.SetValue("Arrow",original,RegistryValueKind.ExpandString);
            current.SetValue("Pin","original-pin");
            current.SetValue("","original");
            current.SetValue("CursorBaseSize",48);
            using(var themes=new CursorThemes(system.Folder))
            {
                Expect(themes.Gallery.Count==44 && themes.Gallery.Select(t=>t.Id).Distinct().Count()==44 &&
                    themes.Gallery.Select(t=>t.Label).Distinct().Count()==44,"44 unique themes");
                int total=0,left=-1,right=-1;
                foreach(var theme in themes.Gallery)
                {
                    var files=themes.Prepare(theme.Id);
                    if(theme.IsNew)
                    {
                        foreach(var pair in files)
                        {
                            int x=VerifyHotspot(pair.Value);
                            if(pair.Key=="Arrow" && theme.Id=="blue-9") right=x;
                            if(pair.Key=="Arrow" && theme.Id=="blue-9-left") left=x;
                        }
                    }
                    Expect(files.Count>=15 && files.Values.All(File.Exists),theme.Id+" "+files.Count+" native handles");
                    total+=files.Count;
                }
                Expect(total==724,"all 724 cursor files loaded");
                Expect(left>right && right>=0,"left-handed arrow moves the hotspot to the right tip");
            }
            Window w;
            using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Settings.xaml"))
                w=(Window)XamlReader.Load(stream);
            using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Main.xaml"))
                w.Resources.MergedDictionaries.Add(((Window)XamlReader.Load(stream)).Resources);
            using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("QigeLogo.xaml"))
                w.Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Load(stream));
            foreach(var id in new[]{"SettingsNavigationScroll","CursorGalleryScroll"})
                ((ScrollViewer)w.FindName(id)).Resources[typeof(System.Windows.Controls.Primitives.ScrollBar)]=w.Resources["RailScroll"];
            ((Panel)w.Content).Background=w.Background;
            w.ShowActivated=false;
            var editor=new CursorSettings(w,system);
            var list=(ListBox)w.FindName("CursorList");
            var samples=(ItemsControl)w.FindName("CursorSamples");
            var apply=(Button)w.FindName("ApplyCursor");
            var restore=(Button)w.FindName("RestoreCursor");
            var tab=(RadioButton)w.FindName("CursorTab");
            tab.IsChecked=true;
            ((TextBlock)w.FindName("PageTitle")).Text=(string)tab.Content;
            ((Grid)w.FindName("LibraryPane")).Visibility=Visibility.Collapsed;
            var pane=(ScrollViewer)w.FindName("CursorGalleryScroll");
            ((DockPanel)w.FindName("CursorPane")).Visibility=Visibility.Visible;
            editor.Open();
            w.Show();
            try
            {
                Expect(list.Items.Count==44 && !restore.IsEnabled && apply.IsEnabled,"open gallery");
                for(int i=0;i<list.Items.Count;i++)
                {
                    list.SelectedIndex=i; w.UpdateLayout();
                    Expect(samples.Items.Count==6 && samples.Items.Cast<CursorSample>().All(s=>s.Icon!=null && s.Pointer!=null),
                        "preview "+i);
                }
                var filter=(ListBox)w.FindName("CursorFilter");
                filter.SelectedIndex=1;
                w.UpdateLayout();
                Expect(list.Items.Cast<CursorSample>().Count(s=>s.Category=="萌宠")==11,
                    "new themes include eleven animal designs");
                Expect(list.Items.Count==28 && list.Items.Cast<CursorSample>().All(s=>s.IsNew),"new filter includes only the 28 additions");
                Capture(w,"new-themes");
                int categorized=0;
                for(int i=2;i<filter.Items.Count;i++)
                {
                    filter.SelectedIndex=i;
                    string category=(string)((ListBoxItem)filter.SelectedItem).Content;
                    categorized+=list.Items.Count;
                    Expect(list.Items.Count>0 && list.Items.Cast<CursorSample>().All(s=>s.Category==category) &&
                        list.SelectedItem!=null && samples.Items.Count==6,"category preview "+i);
                    if(category=="萌宠")
                    {
                        list.SelectedItem=list.Items.Cast<CursorSample>().Single(s=>s.Id=="pink-yellow-bunny");
                        w.UpdateLayout();
                        Capture(w,"pets");
                    }
                }
                Expect(categorized==44 && calls==0 && !system.CanRestore(),"filters cover all themes without applying any pointer");
                filter.SelectedIndex=0;
                Action<string> choose=id=>list.SelectedItem=list.Items.Cast<CursorSample>().Single(s=>s.Id==id);
                choose("blue-9-left");
                filter.SelectedIndex=2;
                Expect(((CursorSample)list.SelectedItem).Id=="blue-9-left","filter retains a matching left-handed selection");
                filter.SelectedIndex=0;
                choose("mf-mode-2-0-amber");
                Capture(w,"gallery");
                apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Expect(system.ActiveId()=="mf-mode-2-0-amber" && restore.IsEnabled && !apply.IsEnabled &&
                    current.GetValue("Person")!=null && calls==1,"apply animation");
                choose("kenney-pixel");
                apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Expect(system.ActiveId()=="kenney-pixel" && current.GetValue("Person")==null &&
                    (string)current.GetValue("Pin")=="original-pin","15 roles restore optional pointers");
                choose("kawaii-axolotl");
                fail=true;
                apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Expect(system.ActiveId()=="kenney-pixel" && calls==4,"refresh failure rolls back");
                restore.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Expect(!system.CanRestore() && (string)current.GetValue("")=="original" &&
                    current.GetValue("Scheme Source")==null && current.GetValue("Hand")==null &&
                    (int)current.GetValue("CursorBaseSize")==48 && current.GetValueKind("Arrow")==RegistryValueKind.ExpandString &&
                    (string)current.GetValue("Arrow",null,RegistryValueOptions.DoNotExpandEnvironmentNames)==original,
                    "restore raw values, types, absent roles and unrelated setting");
                w.Width=w.MinWidth; w.Height=w.MinHeight;
                w.UpdateLayout();
                pane.ScrollToBottom();
                Capture(w,"small");
                Expect(pane.VerticalOffset>0 && pane.ScrollableWidth==0 && apply.IsVisible && restore.IsVisible &&
                    samples.TranslatePoint(new Point(),w).Y>0,"small windows keep the preview above the scrolling gallery");
                current.SetValue("Arrow","new-user-choice");
                current.SetValue("Scheme Source",2);
                current.DeleteValue("");
                apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var reopened=new CursorSchemes(user,system.Folder,()=>true);
                Expect(reopened.CanRestore() && reopened.ActiveId()=="kawaii-axolotl","backup survives a new session");
                reopened.Restore();
                Expect(current.GetValue("")==null && (int)current.GetValue("Scheme Source")==2 &&
                    (string)current.GetValue("Arrow")=="new-user-choice","new user scheme replaces stale backup");
            }
            finally { w.Close(); }
        }
    }
}
