using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

namespace Qige
{
    internal sealed class DockInputMethod
    {
        public string Name { get; internal set; }
        public BitmapSource Icon { get; internal set; }
        public string Language { get; internal set; }
        internal string Settings="ms-settings:typing";
        internal Func<Task<bool>> Switch;
        private Profile profile;
        private const uint TextService=1,Layout=2,Enabled=2,Substituted=4;
        private static BitmapSource keyboardIcon;

        internal DockInputMethod() { Name="输入法"; }

        internal bool Matches(DockInputMethod other)
        {
            if(other==this) return true;
            if(other==null || profile.Type==0 || profile.Type!=other.profile.Type || profile.Language!=other.profile.Language) return false;
            return profile.Type==Layout ? profile.Layout==other.profile.Layout :
                profile.Id==other.profile.Id && profile.Service==other.profile.Service;
        }

        private static readonly Guid Keyboard=new Guid("34745C63-B2F0-4784-8B67-5E12C8701A31");
        private static readonly Guid Pinyin=new Guid("FA550B04-5AD7-411F-A5AC-CA038EC515D7");
        private static readonly Guid Wubi=new Guid("82590C13-F4DD-44F4-BA1D-8667246FDF8E");

        internal static DockInputMethod Read()
        {
            var input=new DockInputMethod();
            try
            {
                // The Dock does not take focus. Prefer the foreground app's keyboard language.
                uint thread=GetWindowThreadProcessId(GetForegroundWindow(),IntPtr.Zero);
                var layout=GetKeyboardLayout(thread);
                ushort language=LanguageOf(layout);
                Profile profile=ActiveProfile();
                if(profile.Language!=language || profile.Id==Guid.Empty)
                {
                    var configured=ConfiguredServices(language).ToList();
                    profile=configured.Count==1 && !HasExplicitLayout(language,layout)
                        ? configured[0] : new Profile{ Type=Layout, Language=language, Layout=layout };
                }
                input=Describe(profile);
            }
            catch(Exception error) { System.Diagnostics.Trace.TraceWarning(error.Message); }
            return input;
        }

        [UnmanagedFunctionPointer(CallingConvention.Winapi,CharSet=CharSet.Unicode)]
        internal delegate int LayoutLabel(IntPtr layout,[Out] StringBuilder name,int capacity);
        internal static readonly LayoutLabel ReadLabel=NativeCore.Bind<LayoutLabel>("qige_keyboard_name");
        [ThreadStatic] private static IntPtr lastLayout;
        [ThreadStatic] private static string lastName;

        private static string LayoutName(IntPtr layout)
        {
            if(lastLayout==layout && lastName!=null) return lastName;
            var text=new StringBuilder(512);
            string value=ReadLabel!=null && ReadLabel(layout,text,text.Capacity)!=0 ?
                text.ToString() : ResolveAlias(layout);
            lastLayout=layout;
            return lastName=value;
        }

        private static string ResolveAlias(IntPtr layout)
        {
            const string root=@"SYSTEM\CurrentControlSet\Control\Keyboard Layouts";
            uint hkl=unchecked((uint)layout.ToInt64());
            uint id=hkl>>16;
            string key=(id==0 || id==(hkl&65535) ? hkl&65535 : hkl).ToString("X8");
            using(var layouts=Registry.LocalMachine.OpenSubKey(root))
            {
                if(layouts==null) return null;
                if((id&0xf000)==0xf000)
                {
                    string alias=(id&0xfff).ToString("x4");
                    foreach(string name in layouts.GetSubKeyNames())
                        using(var entry=layouts.OpenSubKey(name))
                            if(entry!=null && String.Equals(alias,entry.GetValue("Layout Id") as string,
                                StringComparison.OrdinalIgnoreCase)){key=name;break;}
                }
                using(var entry=layouts.OpenSubKey(key))
                {
                    if(entry==null) return null;
                    string resource=entry.GetValue("Layout Display Name") as string;
                    var name=new StringBuilder(512);
                    if(!String.IsNullOrEmpty(resource) && SHLoadIndirectString(resource,name,name.Capacity,IntPtr.Zero)==0)
                        return name.ToString();
                    return entry.GetValue("Layout Text") as string;
                }
            }
        }

        private static ushort LanguageOf(IntPtr layout) { return unchecked((ushort)layout.ToInt64()); }

        private static DockInputMethod Describe(Profile item)
        {
            var input=item.Type==TextService ? ReadProfile(item.Language,item.Service,item.Id) : new DockInputMethod();
            input.profile=item;
            try { input.Language=CultureInfo.GetCultureInfo(item.Language).DisplayName; }
            catch(CultureNotFoundException) { input.Language="键盘布局"; }
            if(item.Type==Layout)
            {
                input.Name=LayoutName(item.Layout) ?? input.Language;
            }
            if(input.Icon==null)
            {
                if(keyboardIcon==null) keyboardIcon=Discovery.ExecutableIcon(Path.Combine(Environment.SystemDirectory,"osk.exe"));
                input.Icon=keyboardIcon;
            }
            input.Switch=input.Activate;
            return input;
        }

        private static IProfileManager OpenProfiles()
        {
            // WPF text boxes may already own the shared TSF object. Request the
            // interface directly so its managed wrapper need not be our coclass.
            return (IProfileManager)Activator.CreateInstance(ProfilesType);
        }

        internal static DockInputMethod[] ListEnabled()
        {
            var profiles=new List<Profile>();
            var manager=OpenProfiles();
            IProfileEnumerator iterator=null;
            try
            {
                if(manager.EnumProfiles(0,out iterator)==0 && iterator!=null)
                {
                    Profile item;
                    uint fetched;
                    while(iterator.Next(1,out item,out fetched)==0 && fetched==1)
                    {
                        if(item.Category!=Keyboard || (item.Flags & (Enabled|Substituted))!=Enabled) continue;
                        if(item.Type==TextService || (item.Type==Layout && item.Layout!=IntPtr.Zero)) profiles.Add(item);
                    }
                }
            }
            finally
            {
                if(iterator!=null) Marshal.ReleaseComObject(iterator);
                Marshal.ReleaseComObject(manager);
            }
            // Some Windows sessions expose an IME only as its backing keyboard.
            // Resolve the user's configured services instead of listing that keyboard twice.
            var result=new List<DockInputMethod>();
            foreach(var group in profiles.GroupBy(p=>p.Language))
            {
                var services=group.Where(p=>p.Type==TextService).ToList();
                if(services.Count==0) services.AddRange(ConfiguredServices(group.Key));
                var entries=services.Concat(group.Where(p=>p.Type==Layout &&
                    (services.Count==0 || HasExplicitLayout(group.Key,p.Layout))));
                foreach(var item in entries)
                {
                    try
                    {
                        var choice=Describe(item);
                        if(!result.Any(choice.Matches)) result.Add(choice);
                    }
                    catch(Exception error) { System.Diagnostics.Trace.TraceWarning(error.Message); }
                }
            }
            return result.ToArray();
        }

        private static Profile ActiveProfile()
        {
            var manager=OpenProfiles();
            try
            {
                var category=Keyboard;
                Profile profile;
                return manager.GetActiveProfile(ref category,out profile)==0 ? profile : new Profile();
            }
            finally { Marshal.ReleaseComObject(manager); }
        }

        private static RegistryKey UserKeyboards(ushort language)
        {
            return Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\CTF\SortOrder\AssemblyItem\0x"+
                language.ToString("X8")+@"\"+Keyboard.ToString("B"));
        }

        private static bool HasExplicitLayout(ushort language,IntPtr layout)
        {
            using(var list=UserKeyboards(language))
            {
                if(list==null) return false;
                foreach(string key in list.GetSubKeyNames())
                using(var item=list.OpenSubKey(key))
                {
                    Guid service;
                    if(item!=null && Guid.TryParse(item.GetValue("CLSID") as string,out service) && service==Guid.Empty &&
                        Object.Equals(item.GetValue("KeyboardLayout"),unchecked((int)layout.ToInt64()))) return true;
                }
            }
            return false;
        }

        private static IEnumerable<Profile> ConfiguredServices(ushort language)
        {
            using(var list=UserKeyboards(language))
            {
                if(list==null) yield break;
                foreach(string key in list.GetSubKeyNames())
                using(var item=list.OpenSubKey(key))
                {
                    var profile=new Profile { Type=TextService, Language=language };
                    if(item==null || !Guid.TryParse(item.GetValue("CLSID") as string,out profile.Service) ||
                        !Guid.TryParse(item.GetValue("Profile") as string,out profile.Id) || profile.Id==Guid.Empty) continue;
                    string path=ProfileKey(language,profile.Service,profile.Id);
                    using(var registration=Registry.LocalMachine.OpenSubKey(path))
                    using(var preference=Registry.CurrentUser.OpenSubKey(path))
                    {
                        if(registration==null || (preference!=null && Object.Equals(preference.GetValue("Enable"),0))) continue;
                    }
                    yield return profile;
                }
            }
        }

        private async Task<bool> Activate()
        {
            var window=GetForegroundWindow();
            uint thread=GetWindowThreadProcessId(window,IntPtr.Zero);
            if(thread==0) return false;
            var requested=profile;
            var layout=requested.Type==Layout ? requested.Layout : requested.Substitute;
            if(layout==IntPtr.Zero)
                layout=DesktopServices.KeyboardLayout(requested.Language);

            // Use the foreground editor's standard language-change request, without
            // taking focus, synthesizing a shortcut or changing the default layout.
            var before=GetKeyboardLayout(thread);
            if(layout!=IntPtr.Zero && (requested.Type==Layout ? before!=layout : LanguageOf(before)!=requested.Language))
            {
                var info=new GuiThreadInfo { Size=Marshal.SizeOf(typeof(GuiThreadInfo)) };
                var target=GetGUIThreadInfo(thread,ref info) && info.Focus!=IntPtr.Zero ? info.Focus : window;
                const uint inputLanguageChangeRequest=0x0050;
                if(GetForegroundWindow()!=window || !PostMessage(target,inputLanguageChangeRequest,IntPtr.Zero,layout)) return false;
                for(int i=0;i<10 && GetKeyboardLayout(thread)==before;i++) await Task.Delay(25);
                if(GetForegroundWindow()!=window) return false;
                if(requested.Type==Layout && GetKeyboardLayout(thread)==layout) return true;
            }
            // Different IMEs can share an HKL. Select the precise TSF profile too.
            var manager=OpenProfiles();
            try
            {
                const uint forSession=0x20000000,allowLanguageChange=4;
                int result=manager.ActivateProfile(requested.Type,requested.Language,ref requested.Service,ref requested.Id,
                    requested.Type==Layout ? requested.Layout : IntPtr.Zero,forSession|allowLanguageChange);
                if(result!=0) return Matches(Read());
            }
            finally { Marshal.ReleaseComObject(manager); }
            for(int i=0;i<10;i++)
            {
                if(GetForegroundWindow()!=window) return false;
                if(Matches(Read())) return true;
                await Task.Delay(35);
            }
            return false;
        }

        private static string ProfileKey(ushort language,Guid service,Guid id)
        {
            return @"SOFTWARE\Microsoft\CTF\TIP\"+service.ToString("B")+
                @"\LanguageProfile\0x"+language.ToString("X8")+@"\"+id.ToString("B");
        }

        internal static DockInputMethod ReadProfile(ushort language,Guid service,Guid id)
        {
            var input=new DockInputMethod();
            using(var key=Registry.LocalMachine.OpenSubKey(ProfileKey(language,service,id)))
            {
                if(key==null) return input;
                if(id==Pinyin) input.Settings="ms-settings:regionlanguage-chsime-pinyin";
                else if(id==Wubi) input.Settings="ms-settings:regionlanguage-chsime-wubi";
                var name=key.GetValue("Display Description") as string ?? key.GetValue("Description") as string;
                if(!String.IsNullOrEmpty(name) && name.StartsWith("@",StringComparison.Ordinal))
                {
                    var label=new StringBuilder(256);
                    name=SHLoadIndirectString(name,label,label.Capacity,IntPtr.Zero)==0 ? label.ToString() : key.GetValue("Description") as string;
                }
                if(!String.IsNullOrWhiteSpace(name)) input.Name=name;
                string file=key.GetValue("IconFile") as string;
                if(!String.IsNullOrWhiteSpace(file))
                {
                    file=Environment.ExpandEnvironmentVariables(file.Trim('"'));
                    if(!Path.IsPathRooted(file)) file=Path.Combine(Environment.SystemDirectory,file);
                    int index;
                    Int32.TryParse(Convert.ToString(key.GetValue("IconIndex")),out index);
                    if(!file.StartsWith(@"\\",StringComparison.Ordinal) && File.Exists(file))
                        input.Icon=Discovery.ExecutableIcon(file,index);
                }
            }
            return input;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Profile
        {
            public uint Type;
            public ushort Language;
            public Guid Service,Id,Category;
            public IntPtr Substitute;
            public uint Caps;
            public IntPtr Layout;
            public uint Flags;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct GuiThreadInfo
        {
            public int Size,Flags;
            public IntPtr Active,Focus,Capture,MenuOwner,MoveSize,Caret;
            public int Left,Top,Right,Bottom;
        }
        [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread,ref GuiThreadInfo info);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern bool PostMessage(IntPtr window,uint message,IntPtr wParam,IntPtr lParam);
        private static readonly Type ProfilesType=Type.GetTypeFromCLSID(new Guid("33C53A50-F456-4884-B049-85FD643ECFED"));
        [ComImport,Guid("71C6E74C-0F28-11D8-A82A-00065B84435C"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IProfileManager
        {
            [PreserveSig] int ActivateProfile(uint type,ushort language,ref Guid service,ref Guid id,IntPtr layout,uint flags);
            void DeactivateProfile();
            void GetProfile();
            [PreserveSig] int EnumProfiles(ushort language,out IProfileEnumerator profiles);
            void ReleaseInputProcessor();
            void RegisterProfile();
            void UnregisterProfile();
            [PreserveSig] int GetActiveProfile(ref Guid category,out Profile profile);
        }
        [ComImport,Guid("71C6E74D-0F28-11D8-A82A-00065B84435C"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IProfileEnumerator
        {
            void Clone();
            [PreserveSig] int Next(uint count,out Profile profile,out uint fetched);
        }
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd,IntPtr process);
        [DllImport("user32.dll")] private static extern IntPtr GetKeyboardLayout(uint thread);
        [DllImport("shlwapi.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        private static extern int SHLoadIndirectString(string source,StringBuilder output,int length,IntPtr reserved);
    }
}
