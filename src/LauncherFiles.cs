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

        public static bool IsDependencyDirectory(string path) { return Dependencies.Contains(Path.GetFileName(path)); }
        public static bool IsLaunchFile(string path) { return LaunchExtensions.Contains(Path.GetExtension(path)); }

        public static AppEntry Read(string path)
        {
            string extension = Path.GetExtension(path);
            if (!LaunchExtensions.Contains(extension)) return null;

            string name = Path.GetFileNameWithoutExtension(path);
            if (Maintenance.IsMatch(name)) return null;
            for (string parent = Path.GetDirectoryName(path); !String.IsNullOrEmpty(parent); parent = Path.GetDirectoryName(parent))
                if (IsDependencyDirectory(parent)) return null;

            if (extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase))
                return IsApplicationShortcut(path) ? AppEntry.FromFile(path, "", false) : null;
            if (extension.Equals(".appref-ms", StringComparison.OrdinalIgnoreCase))
                return File.Exists(path) ? AppEntry.FromFile(path, "", false) : null;
            if (!IsWindowsApplication(path)) return null;

            string description = null;
            try
            {
                var version = FileVersionInfo.GetVersionInfo(path);
                if (IsProductHelper(name, version.ProductName)) return null;
                description = version.FileDescription;
            }
            catch (Win32Exception) { }
            if (!String.IsNullOrWhiteSpace(description))
            {
                if (Maintenance.IsMatch(description)) return null;
                name = description.Trim();
            }
            var entry = AppEntry.FromFile(path, "", false);
            entry.Name = name;
            return entry;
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

        private static bool IsApplicationShortcut(string path)
        {
            var link = (IShellLinkW)new ShellLink();
            try
            {
                ((IPersistFile)link).Load(path, 0);
                var target = new StringBuilder(32768);
                link.GetPath(target, target.Capacity, IntPtr.Zero, 0);
                string file = Environment.ExpandEnvironmentVariables(target.ToString());
                if (String.IsNullOrEmpty(file))
                    return MsiGetShortcutTarget(path, new StringBuilder(39), new StringBuilder(256), new StringBuilder(39)) == 0;
                string extension = Path.GetExtension(file);
                if (extension.Equals(".appref-ms", StringComparison.OrdinalIgnoreCase)) return File.Exists(file);
                if (!extension.Equals(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(file)) return false;
                string name = Path.GetFileNameWithoutExtension(file);
                if (!Maintenance.IsMatch(name)) return true;
                // Squirrel shortcuts start the installed app by passing its name to Update.exe.
                var arguments = new StringBuilder(4096);
                link.GetArguments(arguments, arguments.Capacity);
                return name.Equals("Update", StringComparison.OrdinalIgnoreCase) &&
                    arguments.ToString().StartsWith("--processStart", StringComparison.OrdinalIgnoreCase);
            }
            catch (COMException) { return false; }
            finally { Marshal.FinalReleaseComObject(link); }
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
            void GetWorkingDirectory();
            void SetWorkingDirectory();
            [PreserveSig] int GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int length);
        }
    }
}
