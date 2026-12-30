using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Text.RegularExpressions;

namespace Qige
{
    internal static class LauncherFiles
    {
        public const string Extensions = "exe;lnk;appref-ms";
        private static readonly HashSet<string> LaunchExtensions = new HashSet<string>(
            Array.ConvertAll(Extensions.Split(';'), extension => "." + extension), StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> Dependencies = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "node_modules", "app.asar.unpacked", "redist", "_redist", "_CommonRedist", "redistributables", ".git"
        };
        private static readonly Regex Maintenance = new Regex(
            @"(^|[\s._-])(setup\d*|install\d*|installer\d*|uninst\d*|unins\d*|uninstall\w*|update\d*|updater|helper|service|crashpad\w*|crashreport\w*)(?=$|[\s._-])" +
            @"|(?:uninstaller|updater|helper|service|serverhost|crashreporter|crashhandler)(?:32|64)?$" +
            @"|卸载|安装程序|更新程序|服务程序|崩溃报告",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex ComponentDescription = new Regex(
            @"\b(component|subprocess|plug-?in|add-?in|extension pack|preview generator)\s*$|组件$|插件$|扩展包$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex AuxiliaryName = new Regex(
            @"^(?:BaiduNetdisk(?:Host|Render(?:er)?|Unite|Update|ImageViewer)|BugReport(?:er)?|CrashReport(?:er)?|AcTranslators|AdMigrator|Autodesk Hardcopy(?: component)?|Autodesk Material Preview Generator)(?:32|64)?$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static bool IsDependencyDirectory(string path) { return Dependencies.Contains(Path.GetFileName(path)); }
        public static bool IsLaunchFile(string path) { return LaunchExtensions.Contains(Path.GetExtension(path)); }

        // A portable app may have no Windows registration. Require the directory,
        // executable and version information to independently identify the same app.
        internal static bool IsPortableMain(string path)
        {
            if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return false;
            string name = Path.GetFileNameWithoutExtension(path);
            string folder = Path.GetFileName(Path.GetDirectoryName(path));
            // Electron distributions normally contain electron/electron.exe regardless of the actual app name.
            if (name.Equals("electron", StringComparison.OrdinalIgnoreCase)) return false;
            if (!String.Equals(name, folder, StringComparison.OrdinalIgnoreCase) ||
                Maintenance.IsMatch(name) || AuxiliaryName.IsMatch(name)) return false;
            try
            {
                var version = FileVersionInfo.GetVersionInfo(path);
                return String.Equals(name, version.ProductName, StringComparison.OrdinalIgnoreCase) ||
                    String.Equals(name, version.FileDescription, StringComparison.OrdinalIgnoreCase);
            }
            catch (Win32Exception) { return false; }
        }

        public static AppEntry Read(string path)
        {
            string extension = Path.GetExtension(path);
            if (!LaunchExtensions.Contains(extension)) return null;

            string name = Path.GetFileNameWithoutExtension(path);
            if (Maintenance.IsMatch(name) || AuxiliaryName.IsMatch(name)) return null;
            for (string parent = Path.GetDirectoryName(path); !String.IsNullOrEmpty(parent); parent = Path.GetDirectoryName(parent))
                if (IsDependencyDirectory(parent)) return null;

            if (extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase))
                return ReadShortcut(path, true) != null ? AppEntry.FromFile(path, "", false) : null;
            if (extension.Equals(".appref-ms", StringComparison.OrdinalIgnoreCase))
                return File.Exists(path) ? AppEntry.FromFile(path, "", false) : null;
            if (!IsWindowsApplication(path)) return null;

            if (!ReadApplicationName(path, out name)) return null;
            var entry = AppEntry.FromFile(path, "", false);
            entry.Name = name;
            return entry;
        }

        internal static bool ReadApplicationName(string path, out string name)
        {
            name = Path.GetFileNameWithoutExtension(path);
            if (AuxiliaryName.IsMatch(name)) return false;
            string description = null;
            try
            {
                var version = FileVersionInfo.GetVersionInfo(path);
                if (IsProductHelper(name, version.ProductName)) return false;
                description = version.FileDescription;
            }
            catch (Win32Exception) { }
            if (!String.IsNullOrWhiteSpace(description))
            {
                if (Maintenance.IsMatch(description) || ComponentDescription.IsMatch(description)) return false;
                name = description.Trim();
            }
            return true;
        }

        private static bool IsProductHelper(string name, string product)
        {
            return (String.Equals(product, "7-Zip", StringComparison.OrdinalIgnoreCase) &&
                    String.Equals(name, "7zG", StringComparison.OrdinalIgnoreCase)) ||
                   (String.Equals(product, "AutoCAD", StringComparison.OrdinalIgnoreCase) &&
                    String.Equals(name, "AcTranslators", StringComparison.OrdinalIgnoreCase));
        }

        private static bool IsWindowsApplication(string path)
        {
            using (var reader = new BinaryReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)))
            {
                if (reader.BaseStream.Length < 64 || reader.ReadUInt16() != 0x5A4D) return false;
                reader.BaseStream.Position = 60;
                int header = reader.ReadInt32();
                if (header < 64 || header > reader.BaseStream.Length - 94) return false;
                reader.BaseStream.Position = header;
                if (reader.ReadUInt32() != 0x00004550) return false;
                reader.BaseStream.Position = header + 20L;
                if (reader.ReadUInt16() < 70 || (reader.ReadUInt16() & 0x2000) != 0) return false;
                ushort format = reader.ReadUInt16();
                if (format != 0x10b && format != 0x20b) return false;
                reader.BaseStream.Position = header + 24L + 68;
                return reader.ReadUInt16() == 2; // Windows GUI subsystem.
            }
        }

        internal sealed class Shortcut
        {
            public string Path, Target, Arguments;
            public string WorkingDirectory = "";
        }

        [UnmanagedFunctionPointer(CallingConvention.Winapi,CharSet=CharSet.Unicode)]
        internal delegate int ReadLink(string path,IntPtr buffer,int characters);
        internal static readonly ReadLink NativeLink=NativeCore.Bind<ReadLink>("qige_shortcut_read");

        internal static Shortcut ReadShortcut(string path, bool checkTarget)
        {
            IShellLinkW link=null;
            try
            {
                if (Maintenance.IsMatch(Path.GetFileNameWithoutExtension(path))) return null;
                string raw=null,arguments=null,directory=null;
                if(NativeLink!=null)
                {
                    // Copy only the used characters into managed strings. Release
                    // the long-path workspace even on broken or inaccessible links.
                    const int length=32768,count=length*2+4096;
                    var buffer=Marshal.AllocCoTaskMem(count*2);
                    try
                    {
                        int read=NativeLink(path,buffer,count);
                        if(read==0) return null;
                        if(read>0)
                        {
                            raw=Marshal.PtrToStringUni(buffer);
                            directory=Marshal.PtrToStringUni(IntPtr.Add(buffer,length*2));
                            arguments=Marshal.PtrToStringUni(IntPtr.Add(buffer,length*4));
                        }
                    }
                    finally { Marshal.FreeCoTaskMem(buffer); }
                }
                if(raw==null)
                {
                    link=(IShellLinkW)new ShellLink();
                    ((IPersistFile)link).Load(path,0);
                    var target=new StringBuilder(32768);
                    link.GetPath(target,target.Capacity,IntPtr.Zero,0);
                    raw=target.ToString();
                    var argsBuffer=new StringBuilder(4096);
                    link.GetArguments(argsBuffer,argsBuffer.Capacity);
                    arguments=argsBuffer.ToString();
                    target.Clear();
                    link.GetWorkingDirectory(target,target.Capacity);
                    directory=target.ToString();
                }
                string file = Environment.ExpandEnvironmentVariables(raw);
                if (String.IsNullOrEmpty(file))
                    return checkTarget && MsiGetShortcutTarget(path, new StringBuilder(39), new StringBuilder(256), new StringBuilder(39)) == 0
                        ? new Shortcut { Path = path, Target = path, Arguments = "" } : null;
                string extension = Path.GetExtension(file);
                if (!extension.Equals(".exe", StringComparison.OrdinalIgnoreCase) && !extension.Equals(".appref-ms", StringComparison.OrdinalIgnoreCase)) return null;
                if (checkTarget && !File.Exists(file)) return null;
                string name = Path.GetFileNameWithoutExtension(file);
                string args = arguments.Trim();
                if (Maintenance.IsMatch(name) && !(name.Equals("Update", StringComparison.OrdinalIgnoreCase) &&
                    Regex.IsMatch(args, @"^--processStart(?:AndWait)?(?:\s|=)", RegexOptions.IgnoreCase))) return null;
                string working = Environment.ExpandEnvironmentVariables(directory).TrimEnd('\\', '/');
                return new Shortcut { Path = path, Target = file, Arguments = args,
                    WorkingDirectory = String.Equals(working, Path.GetDirectoryName(file), StringComparison.OrdinalIgnoreCase) ? "" : working };
            }
            // IPersistFile can surface a missing or locked .lnk as a managed I/O
            // error. Keep the saved path even when its target cannot be resolved.
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (COMException) { return null; }
            catch (ArgumentException) { return null; }
            finally { if(link!=null) Marshal.FinalReleaseComObject(link); }
        }

        [DllImport("msi.dll", CharSet = CharSet.Unicode)]
        private static extern uint MsiGetShortcutTarget(string shortcut, StringBuilder product, StringBuilder feature, StringBuilder component);

        [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
        private class ShellLink { }

        [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellLinkW
        {
            [PreserveSig] int GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int length, IntPtr findData, uint flags);
            void GetIDList();
            void SetIDList();
            void GetDescription();
            void SetDescription();
            [PreserveSig] int GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder directory, int length);
            void SetWorkingDirectory();
            [PreserveSig] int GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int length);
        }
    }
}
