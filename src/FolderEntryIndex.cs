using System;
using System.Collections.Generic;
using System.IO;
using System.Security;
using System.Threading;
using Microsoft.Win32;

namespace Qige
{
    // Read once per scan. Match the complete target path so an installed app cannot
    // accidentally vouch for a second copy inside an installer or extension bundle.
    internal sealed class FolderEntryIndex
    {
        public readonly Dictionary<string, List<LauncherFiles.Shortcut>> Shortcuts =
            new Dictionary<string, List<LauncherFiles.Shortcut>>(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> Registered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public FolderEntryIndex(string folder, CancellationToken token, Discovery result)
        {
            string prefix = folder == null ? "" : Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            foreach (var location in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms })
            {
                string menu = Environment.GetFolderPath(location);
                if (String.IsNullOrEmpty(menu) || !Directory.Exists(menu)) continue;
                foreach (var path in Discovery.EnumerateLaunchers(menu, true, token, result))
                {
                    if (!path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) continue;
                    var link = LauncherFiles.ReadShortcut(path, false);
                    if (link == null || !link.Target.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                    List<LauncherFiles.Shortcut> group;
                    if (!Shortcuts.TryGetValue(link.Target, out group)) Shortcuts[link.Target] = group = new List<LauncherFiles.Shortcut>();
                    group.Add(link);
                }
            }

            foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
            foreach (var view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    using (var root = RegistryKey.OpenBaseKey(hive, view))
                    using (var paths = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths"))
                    {
                        if (paths == null) continue;
                        foreach (var name in paths.GetSubKeyNames())
                        {
                            token.ThrowIfCancellationRequested();
                            try
                            {
                                using (var key = paths.OpenSubKey(name))
                                {
                                    var value = key == null ? null : key.GetValue("") as string;
                                    if (String.IsNullOrWhiteSpace(value)) continue;
                                    string path = Environment.ExpandEnvironmentVariables(value.Trim().Trim('"'));
                                    if (!Path.IsPathRooted(path)) continue;
                                    if (Path.GetExtension(path) == "") path += ".exe";
                                    if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) Registered.Add(Path.GetFullPath(path));
                                }
                            }
                            catch (ArgumentException) { }
                            catch (IOException) { result.Skipped++; }
                            catch (SecurityException) { result.Skipped++; }
                            catch (UnauthorizedAccessException) { result.Skipped++; }
                        }
                    }
                }
                catch (IOException) { result.Skipped++; }
                catch (SecurityException) { result.Skipped++; }
                catch (UnauthorizedAccessException) { result.Skipped++; }
            }
        }
    }
}
