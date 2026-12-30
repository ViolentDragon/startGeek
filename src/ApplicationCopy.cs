using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace Qige
{
    internal sealed class ApplicationCopy
    {
        internal readonly string Key;
        internal readonly Version Version = new Version(0, 0);

        private static bool IsBundled(string target)
        {
            var folders = Path.GetDirectoryName(target).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return folders.Any(folder => LauncherFiles.IsDependencyDirectory(folder) ||
                folder.Equals("vendor", StringComparison.OrdinalIgnoreCase) ||
                folder.Equals("third_party", StringComparison.OrdinalIgnoreCase) ||
                folder.Equals("runtime", StringComparison.OrdinalIgnoreCase) ||
                folder.Equals("runtimes", StringComparison.OrdinalIgnoreCase) ||
                folder.EndsWith("-runtime", StringComparison.OrdinalIgnoreCase));
        }

        internal ApplicationCopy(string target)
        {
            Key = target;
            if (!target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return;
            try
            {
                if (IsBundled(target)) return;
                var info = FileVersionInfo.GetVersionInfo(target);
                string file = Path.GetFileName(target);
                if (String.IsNullOrWhiteSpace(info.CompanyName) || String.IsNullOrWhiteSpace(info.ProductName) ||
                    String.IsNullOrWhiteSpace(info.OriginalFilename)) return;
                // Generic runtimes can carry the vendor's unchanged metadata in unrelated packages.
                if (String.Equals(info.ProductName.Trim(), "Electron", StringComparison.OrdinalIgnoreCase) ||
                    String.Equals(file, "javaw.exe", StringComparison.OrdinalIgnoreCase) ||
                    String.Equals(file, "pythonw.exe", StringComparison.OrdinalIgnoreCase) ||
                    String.Equals(file, "dotnet.exe", StringComparison.OrdinalIgnoreCase)) return;
                Key = String.Join("\0", file, info.CompanyName.Trim(), info.ProductName.Trim(),
                    info.OriginalFilename.Trim(), (info.FileDescription ?? "").Trim());
                Version = new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, info.FilePrivatePart);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (Win32Exception) { }
            catch (ArgumentException) { }
        }

        internal static string FileName(AppEntry entry)
        {
            try { return Path.GetFileName(entry.ComparisonTarget); }
            catch (ArgumentException) { return entry.Target; }
        }

        internal static bool Prefer(AppEntry candidate, AppEntry current)
        {
            if (candidate.Unverified != current.Unverified) return !candidate.Unverified;
            int version = candidate.Copy.Version.CompareTo(current.Copy.Version);
            if (version != 0) return version > 0;
            bool shortcut = candidate.Target.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase);
            if (shortcut != current.Target.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return shortcut;
            if (candidate.Target.Length != current.Target.Length) return candidate.Target.Length < current.Target.Length;
            return StringComparer.OrdinalIgnoreCase.Compare(candidate.Target, current.Target) < 0;
        }

        internal static List<AppEntry> Unique(IEnumerable<AppEntry> entries, bool keepSettings = false)
        {
            var items = entries as List<AppEntry> ?? entries.ToList();
            // Most filenames occur once. No per-file grouping arrays or duplicate collection.
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var repeated = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var entry in items)
            {
                string name=FileName(entry);
                if(!seen.Add(name)) repeated.Add(name);
            }
            if (repeated.Count == 0) return items;
            var result = new List<AppEntry>(items.Count);
            var slots = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in items)
            {
                if (!repeated.Contains(FileName(entry))) { result.Add(entry); continue; }
                int slot;
                if (!slots.TryGetValue(entry.Copy.Key, out slot))
                {
                    slots.Add(entry.Copy.Key, result.Count);
                    result.Add(entry);
                    continue;
                }
                var current = result[slot];
                var chosen = Prefer(entry, current) ? entry : current;
                // Keep the library label, group, icon and pin when a newer copy replaces its target.
                result[slot] = keepSettings ? new AppEntry {
                    Target = chosen.Target, Name = current.Name,
                    Category = current.AllOnly || !String.IsNullOrEmpty(current.Category) ? current.Category : entry.Category,
                    IsNew = current.IsNew, AllOnly = current.AllOnly,
                    IconPng = current.IconPng ?? entry.IconPng, KeepOnPanel = current.KeepOnPanel || entry.KeepOnPanel,
                    LastOpenedUtcTicks = Math.Max(current.LastOpenedUtcTicks, entry.LastOpenedUtcTicks),
                    ScanTarget = chosen.ScanTarget, Unverified = chosen.Unverified
                } : chosen;
            }
            return result;
        }
    }
}
