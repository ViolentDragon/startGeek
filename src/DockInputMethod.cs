using Microsoft.Win32;
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Media.Imaging;

namespace Qige
{
    internal sealed class DockInputMethod
    {
        internal string Name="输入法设置";
        internal string Settings="ms-settings:typing";
        internal BitmapSource Icon;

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
                ushort language=unchecked((ushort)GetKeyboardLayout(thread).ToInt64());
                Profile profile=ActiveProfile();
                if(profile.Language!=language || profile.Id==Guid.Empty)
                    profile=SingleProfile(language);
                if(profile.Id!=Guid.Empty) input=ReadProfile(profile.Language,profile.Service,profile.Id);
            }
            catch(Exception error) { System.Diagnostics.Trace.TraceWarning(error.Message); }
            if(input.Icon==null)
            {
                // Plain keyboard layouts have no TIP icon. Use Windows' keyboard resource.
                try { input.Icon=Discovery.ExecutableIcon(Path.Combine(Environment.SystemDirectory,"osk.exe")); }
                catch(Exception error) { System.Diagnostics.Trace.TraceWarning(error.Message); }
            }
            return input;
        }

        private static Profile ActiveProfile()
        {
            var manager=(IProfileManager)new InputProfiles();
            try
            {
                var category=Keyboard;
                Profile profile;
                return manager.GetActiveProfile(ref category,out profile)==0 ? profile : new Profile();
            }
            finally { Marshal.ReleaseComObject(manager); }
        }

        // A foreground thread can use a different input language than our own.
        // Only infer a profile when there is exactly one choice for that language.
        private static Profile SingleProfile(ushort language)
        {
            var profile=new Profile { Language=language };
            using(var list=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\CTF\SortOrder\AssemblyItem\0x"+
                language.ToString("X8")+@"\"+Keyboard.ToString("B")))
            {
                if(list==null) return profile;
                var keys=list.GetSubKeyNames();
                if(keys.Length!=1) return profile;
                using(var item=list.OpenSubKey(keys[0]))
                {
                    if(item!=null && Guid.TryParse(item.GetValue("CLSID") as string,out profile.Service))
                        Guid.TryParse(item.GetValue("Profile") as string,out profile.Id);
                }
            }
            return profile;
        }

        internal static DockInputMethod ReadProfile(ushort language,Guid service,Guid id)
        {
            var input=new DockInputMethod();
            using(var key=Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\CTF\TIP\"+service.ToString("B")+
                @"\LanguageProfile\0x"+language.ToString("X8")+@"\"+id.ToString("B")))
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
        [ComImport,Guid("33C53A50-F456-4884-B049-85FD643ECFED")] private class InputProfiles { }
        [ComImport,Guid("71C6E74C-0F28-11D8-A82A-00065B84435C"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IProfileManager
        {
            // Unused ITfInputProcessorProfileMgr slots preceding GetActiveProfile.
            void ActivateProfile();
            void DeactivateProfile();
            void GetProfile();
            void EnumProfiles();
            void ReleaseInputProcessor();
            void RegisterProfile();
            void UnregisterProfile();
            [PreserveSig] int GetActiveProfile(ref Guid category,out Profile profile);
        }
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd,IntPtr process);
        [DllImport("user32.dll")] private static extern IntPtr GetKeyboardLayout(uint thread);
        [DllImport("shlwapi.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        private static extern int SHLoadIndirectString(string source,StringBuilder output,int length,IntPtr reserved);
    }
}
