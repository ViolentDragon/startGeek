using System;
using System.IO;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Windows.Forms;

namespace Qige
{
    internal interface ILoginTask
    {
        bool IsEnabled();
        void Configure(bool enabled, Preferences prefs);
        void Repair(Preferences prefs);
    }

    internal sealed class LoginTask : ILoginTask
    {
        private const string Source = "Qige.Launcher";
        private const int RestartCount = 2;
        private const string RestartInterval = "PT1M";
        private readonly string executable;
        private static string Sid { get { using(var user=WindowsIdentity.GetCurrent())return user.User.Value; } }

        internal LoginTask(string executable)
        {
            this.executable = Path.GetFullPath(executable);
        }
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
        public bool IsEnabled()
        {
            dynamic service=Connect();
            try
            {
                dynamic task=Existing(service.GetFolder(@"\"),"QigeLauncher_"+Sid);
                return task != null && task.Enabled && IsOwned(task);
            }
            finally{Marshal.ReleaseComObject(service);}
        }
        public void Configure(bool enabled,Preferences prefs)
        {
            string sid=Sid,name="QigeLauncher_"+sid;
            dynamic service=Connect();
            try
            {
                dynamic root=service.GetFolder(@"\");
                dynamic existing=Existing(root,name);
                if(existing!=null && !IsOwned(existing))
                    throw new InvalidOperationException("同名任务已被其他程序使用。");
                if(!enabled){if(existing!=null)root.DeleteTask(name,0);return;}
                Register(service,root,name,sid,Arguments(prefs),6);
            }
            finally{Marshal.ReleaseComObject(service);}
        }

        public void Repair(Preferences prefs)
        {
            string sid=Sid,name="QigeLauncher_"+sid;
            dynamic service=Connect();
            try
            {
                dynamic root=service.GetFolder(@"\");
                dynamic existing=Existing(root,name);
                if (existing==null || !existing.Enabled || !IsOwned(existing)) return;
                string arguments=Arguments(prefs);
                dynamic definition=existing.Definition;
                if (definition.Actions.Count==1 && definition.Triggers.Count==1)
                {
                    dynamic action=definition.Actions.Item(1);
                    dynamic trigger=definition.Triggers.Item(1);
                    dynamic settings=definition.Settings;
                    if (action.Type==0 && trigger.Type==9 && trigger.Enabled &&
                        String.Equals((string)action.Path,executable,StringComparison.OrdinalIgnoreCase) &&
                        String.Equals((string)action.WorkingDirectory,Path.GetDirectoryName(executable),StringComparison.OrdinalIgnoreCase) &&
                        action.Arguments==arguments && !settings.RunOnlyIfIdle && !settings.RunOnlyIfNetworkAvailable &&
                        !settings.DisallowStartIfOnBatteries && !settings.StopIfGoingOnBatteries &&
                        settings.ExecutionTimeLimit=="PT0S" && settings.RestartCount==RestartCount &&
                        settings.RestartInterval==RestartInterval) return;
                }
                Register(service,root,name,sid,arguments,4);
            }
            finally{Marshal.ReleaseComObject(service);}
        }

        private static bool IsOwned(dynamic task) { return task.Definition.RegistrationInfo.Source==Source; }

        private static string Arguments(Preferences prefs)
        {
            return String.Format(CultureInfo.InvariantCulture,"--startup {0} {1}",prefs.Modifiers,prefs.Key);
        }

        private void Register(dynamic service,dynamic root,string name,string sid,string arguments,int flags)
        {
            dynamic task=service.NewTask(0);
            task.RegistrationInfo.Source=Source;task.RegistrationInfo.Description="登录后立即在后台启动启格并注册呼出快捷键。";
            task.Principal.UserId=sid;task.Principal.LogonType=3;task.Principal.RunLevel=0;
            dynamic trigger=task.Triggers.Create(9);trigger.UserId=sid;trigger.Delay="PT0S";
            task.Settings.DisallowStartIfOnBatteries=false;task.Settings.StopIfGoingOnBatteries=false;
            task.Settings.ExecutionTimeLimit="PT0S";task.Settings.MultipleInstances=2;task.Settings.Priority=5;
            task.Settings.RestartInterval=RestartInterval;task.Settings.RestartCount=RestartCount;
            dynamic action=task.Actions.Create(0);
            action.Path=executable;
            action.WorkingDirectory=Path.GetDirectoryName(executable);
            action.Arguments=arguments;
            root.RegisterTaskDefinition(name,task,flags,sid,null,3,null);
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
