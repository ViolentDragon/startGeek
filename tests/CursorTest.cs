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
                Expect(themes.Gallery.Count==16 && themes.Gallery.Select(t=>t.Id).Distinct().Count()==16,"16 unique themes");
                int total=0;
                foreach(var theme in themes.Gallery)
                {
                    var files=themes.Prepare(theme.Id);
                    Expect(files.Count>=15 && files.Values.All(File.Exists),theme.Id+" "+files.Count+" native handles");
                    total+=files.Count;
                }
                Expect(total==262,"all 262 cursor files loaded");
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
                Expect(list.Items.Count==16 && !restore.IsEnabled && apply.IsEnabled,"open gallery");
                for(int i=0;i<16;i++)
                {
                    list.SelectedIndex=i; w.UpdateLayout();
                    Expect(samples.Items.Count==6 && samples.Items.Cast<CursorSample>().All(s=>s.Icon!=null && s.Pointer!=null),
                        "preview "+i);
                }
                Expect(calls==0 && !system.CanRestore(),"preview does not touch system cursors");
                list.SelectedIndex=5;
                Capture(w,"gallery");
                apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Expect(system.ActiveId()=="black-neon-pulse" && restore.IsEnabled && !apply.IsEnabled &&
                    current.GetValue("Person")!=null && calls==1,"apply animation");
                list.SelectedIndex=8;
                apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Expect(system.ActiveId()=="kenney-pixel" && current.GetValue("Person")==null &&
                    (string)current.GetValue("Pin")=="original-pin","15 roles restore optional pointers");
                list.SelectedIndex=13;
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
