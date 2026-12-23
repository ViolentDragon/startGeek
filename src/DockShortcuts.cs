using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;

namespace Qige
{
    internal static class DockShortcuts
    {
        private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;

        // Start can remove its temporary .lnk as soon as the Drop handler returns.
        // Keep the Shell link intact, including arguments, working directory and packaged app ID.
        internal static AppEntry Capture(string file, string directory)
        {
            if (!File.Exists(file) || !DesktopDock.IsDockFile(file)) return null;
            if (!file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return AppEntry.FromFile(file, "");
            var link = LauncherFiles.ReadShortcut(file, false);
            if (link != null && !File.Exists(link.Target)) return null;
            using (var stream = File.OpenRead(file))
            using (var sha = SHA256.Create())
            {
                // Shell namespace links can be valid without exposing a file-system target.
                if (stream.Length < 76 || stream.ReadByte() != 0x4C) return null;
                stream.Position = 0;
                string hash = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
                string folder = Path.Combine(directory, "DockShortcuts", hash);
                string saved = Path.Combine(folder, Path.GetFileName(file));
                if (!File.Exists(saved))
                {
                    Directory.CreateDirectory(folder);
                    File.Copy(file, saved);
                }
                var entry = AppEntry.FromFile(saved, "");
                entry.DroppedShortcut = file;
                return entry;
            }
        }

        // Old pins only stored the path. Require a unique Start Menu shortcut AND an
        // independently collected executable at its exact destination before reconnecting.
        internal static bool Repair(LibraryData data, IEnumerable<string> menus)
        {
            var settings = data.Settings;
            if (settings.DockPins == null || settings.DockPins.Count == 0) return false;
            var pins = new HashSet<string>(settings.DockPins, Paths);
            var missing = data.Entries.Where(entry => pins.Contains(entry.Target) &&
                entry.Target.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && AppEntry.IsLaunchFile(entry.Target) && !File.Exists(entry.Target) &&
                Paths.Equals(Path.GetFileNameWithoutExtension(entry.Target), entry.Name)).ToList();
            if (missing.Count == 0) return false;

            var names = new HashSet<string>(missing.Select(entry => Path.GetFileName(entry.Target)), Paths);
            var scan = new Discovery();
            var candidates = menus.Where(Directory.Exists).Distinct(Paths)
                .SelectMany(menu => Discovery.EnumerateLaunchers(menu, true, CancellationToken.None, scan))
                .Where(path => names.Contains(Path.GetFileName(path))).ToLookup(Path.GetFileName, Paths);
            bool changed = false;
            foreach (var entry in missing)
            {
                var links = candidates[Path.GetFileName(entry.Target)];
                if (links.Count() != 1) continue;
                var link = LauncherFiles.ReadShortcut(links.Single(), true);
                if (link == null || link.Arguments.Length != 0 || link.WorkingDirectory.Length != 0 ||
                    !link.Target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                var installed = data.Entries.FirstOrDefault(app => Paths.Equals(app.Target, link.Target));
                if (installed == null || !Paths.Equals(entry.Category, installed.Category) || entry.AllOnly != installed.AllOnly) continue;
                settings = Redirect(settings, entry.Target, installed.Target);
                if (Paths.Equals(installed.Name, Path.GetFileNameWithoutExtension(installed.Target)))
                    installed.Name = entry.Name;
                installed.IconPng = installed.IconPng ?? entry.IconPng;
                installed.LastOpenedUtcTicks = Math.Max(installed.LastOpenedUtcTicks, entry.LastOpenedUtcTicks);
                installed.KeepOnPanel |= entry.KeepOnPanel;
                data.Entries.Remove(entry);
                changed = true;
            }
            data.Settings = settings;
            return changed;
        }

        internal static Preferences Redirect(Preferences original, string from, string to)
        {
            var settings = original.Copy();
            Func<string,string> redirect = path => Paths.Equals(path, from) ? to : path;
            if (settings.DockPins != null) settings.DockPins = settings.DockPins.Select(redirect).Distinct(Paths).ToList();
            if (settings.DockOrder != null) settings.DockOrder = settings.DockOrder.Select(redirect).Distinct(Paths).ToList();
            settings.IslandMusicTarget = redirect(settings.IslandMusicTarget);
            return settings;
        }
    }
}
