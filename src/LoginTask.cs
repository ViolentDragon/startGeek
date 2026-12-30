using System;
using System.IO;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Principal;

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
        [UnmanagedFunctionPointer(CallingConvention.Winapi,CharSet=CharSet.Unicode)]
        private delegate int TaskService(int command,string name,string sid,string executable,string directory,string arguments);
        private static readonly TaskService Service=NativeCore.Bind<TaskService>("qige_login_task");

        private bool Run(int command,Preferences prefs)
        {
            var sid=Sid;
            int result=Service(command,"QigeLauncher_"+sid,sid,executable,Path.GetDirectoryName(executable),
                prefs==null ? "" : Arguments(prefs));
            if(result==unchecked((int)0x800700b7)) throw new InvalidOperationException("同名任务已被其他程序使用。");
            if(result<0) throw new COMException("无法访问 Windows 任务计划程序。",result);
            return result!=0;
        }
        internal bool ValidateDefinition(Preferences prefs) {return Service!=null && Run(4,prefs);}

        private static object Connect()
        {
            var service=Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service",true));
            Automation.Call(service,"Connect");
            return service;
        }
        private static object Existing(object folder,string name)
        {
            try{return Automation.Call(folder,"GetTask",name);}
            catch(FileNotFoundException){return null;}
            catch(COMException ex){if(ex.ErrorCode==unchecked((int)0x80070002))return null;throw;}
        }
        public bool IsEnabled()
        {
            if(Service!=null) return Run(0,null);
            object service=Connect();
            try
            {
                object task=Existing(Automation.Call(service,"GetFolder",@"\"),"QigeLauncher_"+Sid);
                return task != null && (bool)Automation.Get(task,"Enabled") && IsOwned(task);
            }
            finally{Marshal.ReleaseComObject(service);}
        }
        public void Configure(bool enabled,Preferences prefs)
        {
            if(Service!=null){Run(enabled ? 2 : 1,prefs);return;}
            string sid=Sid,name="QigeLauncher_"+sid;
            object service=Connect();
            try
            {
                object root=Automation.Call(service,"GetFolder",@"\");
                object existing=Existing(root,name);
                if(existing!=null && !IsOwned(existing))
                    throw new InvalidOperationException("同名任务已被其他程序使用。");
                if(!enabled){if(existing!=null)Automation.Call(root,"DeleteTask",name,0);return;}
                Register(service,root,name,sid,Arguments(prefs),6);
            }
            finally{Marshal.ReleaseComObject(service);}
        }

        public void Repair(Preferences prefs)
        {
            if(Service!=null){Run(3,prefs);return;}
            string sid=Sid,name="QigeLauncher_"+sid;
            object service=Connect();
            try
            {
                object root=Automation.Call(service,"GetFolder",@"\");
                object existing=Existing(root,name);
                if (existing==null || !(bool)Automation.Get(existing,"Enabled") || !IsOwned(existing)) return;
                string arguments=Arguments(prefs);
                var definition=Automation.Get(existing,"Definition");
                var actions=Automation.Get(definition,"Actions");
                var triggers=Automation.Get(definition,"Triggers");
                if((int)Automation.Get(actions,"Count")==1 && (int)Automation.Get(triggers,"Count")==1)
                {
                    var action=Automation.Get(actions,"Item",1);
                    var trigger=Automation.Get(triggers,"Item",1);
                    var settings=Automation.Get(definition,"Settings");
                    if((int)Automation.Get(action,"Type")==0 && (int)Automation.Get(trigger,"Type")==9 &&
                        (bool)Automation.Get(trigger,"Enabled") &&
                        String.Equals((string)Automation.Get(action,"Path"),executable,StringComparison.OrdinalIgnoreCase) &&
                        String.Equals((string)Automation.Get(action,"WorkingDirectory"),Path.GetDirectoryName(executable),StringComparison.OrdinalIgnoreCase) &&
                        (string)Automation.Get(action,"Arguments")==arguments && !(bool)Automation.Get(settings,"RunOnlyIfIdle") &&
                        !(bool)Automation.Get(settings,"RunOnlyIfNetworkAvailable") && !(bool)Automation.Get(settings,"DisallowStartIfOnBatteries") &&
                        !(bool)Automation.Get(settings,"StopIfGoingOnBatteries") && (string)Automation.Get(settings,"ExecutionTimeLimit")=="PT0S" &&
                        (int)Automation.Get(settings,"RestartCount")==RestartCount &&
                        (string)Automation.Get(settings,"RestartInterval")==RestartInterval) return;
                }
                Register(service,root,name,sid,arguments,4);
            }
            finally{Marshal.ReleaseComObject(service);}
        }

        private static bool IsOwned(object task) { return (string)Automation.Get(Automation.Get(Automation.Get(task,"Definition"),"RegistrationInfo"),"Source")==Source; }

        private static string Arguments(Preferences prefs)
        {
            return String.Format(CultureInfo.InvariantCulture,"--startup {0} {1}",prefs.Modifiers,prefs.Key);
        }

        private void Register(object service,object root,string name,string sid,string arguments,int flags)
        {
            var task=Automation.Call(service,"NewTask",0);
            var info=Automation.Get(task,"RegistrationInfo");
            Automation.Set(info,"Source",Source);
            Automation.Set(info,"Description","登录后立即在后台启动启格并注册呼出快捷键。");
            var principal=Automation.Get(task,"Principal");
            Automation.Set(principal,"UserId",sid);
            Automation.Set(principal,"LogonType",3);
            Automation.Set(principal,"RunLevel",0);
            var trigger=Automation.Call(Automation.Get(task,"Triggers"),"Create",9);
            Automation.Set(trigger,"UserId",sid);
            Automation.Set(trigger,"Delay","PT0S");
            var settings=Automation.Get(task,"Settings");
            Automation.Set(settings,"DisallowStartIfOnBatteries",false);
            Automation.Set(settings,"StopIfGoingOnBatteries",false);
            Automation.Set(settings,"ExecutionTimeLimit","PT0S");
            Automation.Set(settings,"MultipleInstances",2);
            Automation.Set(settings,"Priority",5);
            Automation.Set(settings,"RestartInterval",RestartInterval);
            Automation.Set(settings,"RestartCount",RestartCount);
            var action=Automation.Call(Automation.Get(task,"Actions"),"Create",0);
            Automation.Set(action,"Path",executable);
            Automation.Set(action,"WorkingDirectory",Path.GetDirectoryName(executable));
            Automation.Set(action,"Arguments",arguments);
            Automation.Call(root,"RegisterTaskDefinition",name,task,flags,sid,null,3,null);
        }
    }

    // Reserve the requested keys before loading WPF resources, the library or the search engine.
    internal sealed class EarlyHotkey : IDisposable
    {
        private readonly WindowEvents source=new WindowEvents("Qige.Boot");
        private bool bound;
        public Action Activate;
        public bool Queued;
        public EarlyHotkey(uint mods,uint key)
        {
            source.AddHook(Receive);
            bound=source.Register(7818,mods,key);
        }
        private IntPtr Receive(IntPtr hwnd,int message,IntPtr w,IntPtr l,ref bool handled)
        {
            if(message==0x312 && w.ToInt32()==7818)
            {
                handled=true;
                if(Activate==null)Queued=true;else Activate();
            }
            return IntPtr.Zero;
        }
        public void ReleaseBinding(){if(bound){source.Unregister(7818);bound=false;}}
        public void Dispose(){ReleaseBinding();source.Dispose();}
    }
}
