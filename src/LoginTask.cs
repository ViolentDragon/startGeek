using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Windows.Forms;

namespace Qige
{
    internal static class LoginTask
    {
        private const string Source = "Qige.Launcher";
        private static string Sid { get { using(var user=WindowsIdentity.GetCurrent())return user.User.Value; } }
        private static dynamic Connect()
        {
            var service=Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service",true));
            ((dynamic)service).Connect();
            return service;
        }
        private static dynamic Existing(dynamic folder,string name)
        {
            try{return folder.GetTask(name);}
            catch(FileNotFoundException){return null;}
            catch(COMException ex){if(ex.ErrorCode==unchecked((int)0x80070002))return null;throw;}
        }
        public static bool IsEnabled()
        {
            dynamic service=Connect();
            try
            {
                dynamic task=Existing(service.GetFolder(@"\"),"QigeLauncher_"+Sid);
                return task!=null && task.Enabled && task.Definition.RegistrationInfo.Source==Source;
            }
            finally{Marshal.ReleaseComObject(service);}
        }
        public static void Configure(bool enabled,Preferences prefs)
        {
            string sid=Sid,name="QigeLauncher_"+sid;
            dynamic service=Connect();
            try
            {
                dynamic root=service.GetFolder(@"\");
                dynamic existing=Existing(root,name);
                if(existing!=null && existing.Definition.RegistrationInfo.Source!=Source)
                    throw new InvalidOperationException("同名任务已被其他程序使用。");
                if(!enabled){if(existing!=null)root.DeleteTask(name,0);return;}
                dynamic task=service.NewTask(0);
                task.RegistrationInfo.Source=Source;task.RegistrationInfo.Description="登录后立即在后台启动启格并注册呼出快捷键。";
                task.Principal.UserId=sid;task.Principal.LogonType=3;task.Principal.RunLevel=0;
                dynamic trigger=task.Triggers.Create(9);trigger.UserId=sid;trigger.Delay="PT0S";
                task.Settings.DisallowStartIfOnBatteries=false;task.Settings.StopIfGoingOnBatteries=false;
                task.Settings.ExecutionTimeLimit="PT0S";task.Settings.MultipleInstances=2;task.Settings.Priority=5;
                dynamic action=task.Actions.Create(0);
                action.Path=Assembly.GetExecutingAssembly().Location;
                action.WorkingDirectory=Path.GetDirectoryName((string)action.Path);
                action.Arguments="--startup "+prefs.Modifiers+" "+prefs.Key;
                root.RegisterTaskDefinition(name,task,6,sid,null,3,null);
            }
            finally{Marshal.ReleaseComObject(service);}
        }
    }

    // Reserve the requested keys before loading WPF resources, the library or the search engine.
    internal sealed class EarlyHotkey : NativeWindow, IDisposable
    {
        private bool bound;
        public Action Activate;
        public bool Queued;
        public EarlyHotkey(uint mods,uint key)
        {
            CreateHandle(new CreateParams { Caption="Qige.Boot", Parent=new IntPtr(-3) });
            bound=RegisterHotKey(Handle,7818,mods|0x4000,key);
        }
        protected override void WndProc(ref Message message)
        {
            if(message.Msg==0x312 && message.WParam.ToInt32()==7818)
            {
                if(Activate==null)Queued=true;else Activate();
            }
            base.WndProc(ref message);
        }
        public void ReleaseBinding(){if(bound){UnregisterHotKey(Handle,7818);bound=false;}}
        public void Dispose(){ReleaseBinding();DestroyHandle();}
        [DllImport("user32.dll")]static extern bool RegisterHotKey(IntPtr hwnd,int id,uint mods,uint key);
        [DllImport("user32.dll")]static extern bool UnregisterHotKey(IntPtr hwnd,int id);
    }
}
