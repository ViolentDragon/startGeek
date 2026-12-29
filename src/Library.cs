using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Qige
{
    [DataContract]
    public sealed class AppEntry
    {
        [DataMember] public string Target { get; set; }
        [DataMember] public string Name { get; set; }
        [DataMember] public string Category { get; set; }
        [DataMember(EmitDefaultValue=false)] public string IconPng { get; set; }
        [DataMember(EmitDefaultValue=false)] public bool KeepOnPanel { get; set; }
        [DataMember(EmitDefaultValue=false)] public bool IsNew { get; set; }
        [DataMember(EmitDefaultValue=false)] public bool AllOnly { get; set; }
        // Empty string is the existing "未分类" group. Null means no group filter.
        internal string GroupKey { get { return AllOnly ? null : Category; } }
        [DataMember(Name="Favorite",EmitDefaultValue=false)] private bool legacyFavorite;
        [DataMember(EmitDefaultValue=false)] public long LastOpenedUtcTicks { get; set; }
        [OnDeserialized]
        private void RestoreLegacyCollectionMark(StreamingContext context)
        {
            KeepOnPanel |= legacyFavorite;
            legacyFavorite = false;
        }
        internal AppEntry Clone() { return (AppEntry)MemberwiseClone(); }
        internal AppEntry ForCollection(bool defaultToAll)
        {
            var copy=Clone();
            copy.KeepOnPanel=true;
            copy.Unverified=false;
            copy.IsNew=true;
            copy.AllOnly=defaultToAll && String.IsNullOrEmpty(copy.Category);
            return copy;
        }
        internal AppEntry InGroup(string category)
        {
            var copy = Clone();
            copy.AllOnly = false;
            copy.Category = category;
            return copy;
        }
        internal bool Unverified { get; set; }
        internal string ScanTarget { get; set; }
        internal string DroppedShortcut { get; set; }
        internal AppEntry WithTarget(string target)
        {
            var entry = Clone();
            entry.Target = target;
            entry.DroppedShortcut = entry.ScanTarget = entry.comparisonTarget = entry.shortcutPath = null;
            entry.shortcut = null;
            entry.copy = null;
            return entry;
        }
        private string comparisonTarget;
        private string shortcutPath;
        private LauncherFiles.Shortcut shortcut;
        private ApplicationCopy copy;
        private DateTime copyWriteTime;
        private LauncherFiles.Shortcut ReadShortcut()
        {
            if (shortcutPath != Target)
            {
                shortcut = LauncherFiles.ReadShortcut(Target, false);
                shortcutPath = Target;
            }
            return shortcut;
        }

        internal string ComparisonTarget
        {
            get
            {
                if (comparisonTarget == null)
                {
                    string target = ScanTarget ?? Target;
                    if (ScanTarget == null && Target.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                    {
                        var link = ReadShortcut();
                        if (link != null && link.Arguments.Length == 0 && link.WorkingDirectory.Length == 0) target = link.Target;
                    }
                    comparisonTarget = target;
                }
                return comparisonTarget;
            }
        }
        // A shortcut's working directory affects launches, not the process image
        // of its open windows. Keep argument-specific shortcuts independent.
        internal string DockTarget
        {
            get
            {
                if (Target.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase))
                {
                    var link=ReadShortcut();
                    if (link!=null && link.Arguments.Length==0) return link.Target;
                }
                return ComparisonTarget;
            }
        }
        internal ApplicationCopy Copy
        {
            get
            {
                string path = ComparisonTarget;
                DateTime stamp = DateTime.MinValue;
                if (path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    try { stamp = File.GetLastWriteTimeUtc(path); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                    catch (ArgumentException) { }
                }
                if (copy == null || stamp != copyWriteTime)
                {
                    copy = new ApplicationCopy(path);
                    copyWriteTime = stamp;
                }
                return copy;
            }
        }

        public string Detail { get { return IsShellApp ? "开始菜单" : Target; } }
        public bool IsShellApp { get { return Target.StartsWith(ShellPrefix, StringComparison.OrdinalIgnoreCase); } }
        public const string ShellPrefix = @"shell:AppsFolder\";
        public const string FileExtensions = "exe;lnk;appref-ms;msi;msix;msixbundle;appx;appxbundle";

        public static AppEntry FromFile(string path, string category, bool useFileDescription = true)
        {
            string target = Path.GetFullPath(path);
            string extension = Path.GetExtension(target);
            if (!IsLaunchFile(target)) throw new ArgumentException("请选择程序、快捷方式或 Windows 安装包。");

            string name = Path.GetFileNameWithoutExtension(target);
            if (useFileDescription && extension.Equals(".exe", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    var info = FileVersionInfo.GetVersionInfo(target);
                    if (!String.IsNullOrWhiteSpace(info.FileDescription)) name = info.FileDescription.Trim();
                }
                catch (IOException) { }
                catch (System.ComponentModel.Win32Exception) { }
                catch (UnauthorizedAccessException) { }
            }
            return new AppEntry { Target = target, Name = name, Category = category ?? "" };
        }

        public static bool IsLaunchFile(string path)
        {
            try { return AllowedExtensions.Contains(Path.GetExtension(path)); }
            catch (ArgumentException) { return false; }
        }

        private static readonly HashSet<string> AllowedExtensions = new HashSet<string>(
            FileExtensions.Split(';').Select(extension => "." + extension), StringComparer.OrdinalIgnoreCase);

        internal string SearchText { get { return Name + "\n" + Target + "\n" + Category; } }
        public bool Matches(string query)
        {
            query = query.Trim();
            return SearchRank(Name ?? "", SearchFileNames(), query, query.Split((char[])null, StringSplitOptions.RemoveEmptyEntries)) >= 0;
        }
        internal string[] SearchFileNames()
        {
            if (String.IsNullOrEmpty(Target) || IsShellApp) return new string[0];
            try
            {
                string file = Path.GetFileName(Target);
                var link = Target.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? ReadShortcut() : null;
                return link == null ? new[]{file} : new[]{file,Path.GetFileName(link.Target)};
            }
            catch (ArgumentException) { return new string[0]; }
        }
        internal static int SearchRank(string name, string[] files, string query, string[] terms)
        {
            int rank = NameMatchRank(name, query, terms);
            if (rank >= 0) return rank;
            int bestFileRank = Int32.MaxValue;
            foreach (string file in files)
            {
                if (String.IsNullOrEmpty(file)) continue;
                rank = NameMatchRank(file, query, terms);
                if (rank < 0) continue;
                if (rank == 1 && String.Equals(Path.GetFileNameWithoutExtension(file), query, StringComparison.CurrentCultureIgnoreCase))
                    rank = 0;
                bestFileRank = Math.Min(bestFileRank, rank);
            }
            return bestFileRank == Int32.MaxValue ? -1 : bestFileRank + 3;
        }
        private static int NameMatchRank(string name, string query, string[] terms)
        {
            if (name.Equals(query, StringComparison.CurrentCultureIgnoreCase)) return 0;
            if (name.StartsWith(query, StringComparison.CurrentCultureIgnoreCase)) return 1;
            return MatchesTerms(name, terms) ? 2 : -1;
        }
        internal static bool MatchesTerms(string text, string[] terms)
        {
            foreach (var term in terms)
                if (text.IndexOf(term, StringComparison.CurrentCultureIgnoreCase) < 0) return false;
            return true;
        }

        public void Launch() { Launch(ProcessWindowStyle.Normal); }

        internal void Launch(ProcessWindowStyle windowStyle)
        {
            if (!IsShellApp && !File.Exists(Target)) throw new FileNotFoundException("找不到这个程序或快捷方式。", Target);
            if (!IsShellApp)
            {
                // With no "Start in" value Explorer inherits the supplied directory.
                // A private copy of a shortcut must never start an app in the cache.
                var link = Target.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? ReadShortcut() : null;
                string directory = link == null ? Path.GetDirectoryName(Target) :
                    link.WorkingDirectory.Length > 0 ? link.WorkingDirectory : Path.GetDirectoryName(link.Target);
                DesktopShell.Open(Target, directory: directory, style: windowStyle);
                return;
            }
            // Explorer opens AppsFolder application IDs in the current user's session.
            if (Target.IndexOf('"') >= 0) throw new InvalidOperationException("开始菜单应用标识有误。");
            DesktopShell.OpenExplorer("\"" + Target + "\"", windowStyle);
        }
    }

    public enum IslandWidget { Weather, Todos, News, Off }
    public enum TopBarClockPosition { Center, Left, Right }

    [Flags]
    public enum TopBarItem
    {
        None=0, Apps=1, Date=2, Time=4, Input=8, Network=16, Volume=32, Battery=64,
        Quick=128, Cpu=256, Memory=512, Weather=1024, News=2048,
        Devices=Network|Volume|Battery,
        Default=Apps|Date|Time|Input|Devices|Quick
    }

    [DataContract]
    public sealed class IslandTodo
    {
        [DataMember] public string Text { get; set; }
        [DataMember] public bool Done { get; set; }
    }

    [DataContract]
    public sealed class Preferences
    {
        [DataMember] public uint Modifiers { get; set; }
        [DataMember] public uint Key { get; set; }
        [DataMember] public string EverythingInstance { get; set; }
        [DataMember] public bool SearchEntireIndex { get; set; }
        [DataMember] public string DisplayCategory { get; set; }
        [DataMember] public int TabMode { get; set; }
        [DataMember(EmitDefaultValue=false)] public bool HideSettingsButton { get; set; }
        [DataMember(EmitDefaultValue=false)] public bool ShowTopBar { get; set; }
        [DataMember(EmitDefaultValue=false)] public bool OverlayTopBar { get; set; }
        [DataMember(EmitDefaultValue=false)] public bool ClearTopBar { get; set; }
        [DataMember(EmitDefaultValue=false)] public TopBarClockPosition TopBarClock { get; set; }
        [DataMember(EmitDefaultValue=false)] internal AppBarEdge? TopBarEdge { get; set; }
        internal AppBarEdge BarEdge
        {
            get { return TopBarEdge.HasValue && (uint)TopBarEdge.Value<=3 ? TopBarEdge.Value : AppBarEdge.Top; }
        }
        [DataMember(EmitDefaultValue=false)] public TopBarItem? TopBarItems { get; set; }
        [DataMember(EmitDefaultValue=false)] public string TopBarCity { get; set; }
        internal TopBarItem BarItems { get { return TopBarItems ?? TopBarItem.Default; } }
        [DataMember(EmitDefaultValue=false)] public bool HideIsland { get; set; }
        [DataMember(EmitDefaultValue=false)] public bool DisableMessageReminders { get; set; }
        [DataMember(EmitDefaultValue=false)] public bool IslandAlwaysVisible { get; set; }
        [DataMember(EmitDefaultValue=false)] public bool DisablePetWallpaper { get; set; }
        [DataMember(EmitDefaultValue=false)] public bool UseWallpaperEngine { get; set; }
        [DataMember(EmitDefaultValue=false)] internal IslandAnchor IslandPosition { get; set; }
        [DataMember(EmitDefaultValue=false)] public bool HideDock { get; set; }
        [DataMember(EmitDefaultValue=false)] public bool HideWindowsTaskbar { get; set; }
        [DataMember(EmitDefaultValue=false)] public List<string> DockPins { get; set; }
        [DataMember(EmitDefaultValue=false)] public List<string> DockOrder { get; set; }
        [DataMember(EmitDefaultValue=false)] public DockSettings Dock { get; set; }
        [DataMember(EmitDefaultValue=false)] public bool DisableAutoUsbMirror { get; set; }
        [DataMember(EmitDefaultValue=false)] public string IslandCity { get; set; }
        [DataMember(EmitDefaultValue=false)] public IslandWidget IslandWidgetMode { get; set; }
        [DataMember(EmitDefaultValue=false)] public List<IslandTodo> IslandTodos { get; set; }

        internal IslandWidget EffectiveWidget
        {
            get { return Enum.IsDefined(typeof(IslandWidget),IslandWidgetMode) ? IslandWidgetMode : IslandWidget.Weather; }
        }
        [DataMember(EmitDefaultValue=false)] public int IslandMascot { get; set; }
        [DataMember(EmitDefaultValue=false)] public string IslandMascotGif { get; set; }
        [DataMember(EmitDefaultValue=false)] public string IslandMusicTarget { get; set; }
        [DataMember(EmitDefaultValue=false)] public long IslandClearedThroughUtcTicks { get; set; }
        [DataMember(EmitDefaultValue=false)] public long IslandWeChatClearedThroughUtcTicks { get; set; }
        [DataMember(EmitDefaultValue=false)] public long IslandCodexClearedThroughUtcTicks { get; set; }
        [DataMember(EmitDefaultValue=false)] public Dictionary<string,long> IslandSourceClearedThroughUtcTicks { get; set; }
        [DataMember(EmitDefaultValue=false)] public bool CustomTileOrder { get; set; }
        [DataMember(EmitDefaultValue=false)] public AppearanceSettings Appearance { get; set; }

        public Preferences Copy() { return (Preferences)MemberwiseClone(); }

        internal void ClearIslandNotices(string sourceKey,long cutoff)
        {
            if (sourceKey == null)
            {
                IslandClearedThroughUtcTicks = Math.Max(IslandClearedThroughUtcTicks,cutoff);
                if (IslandWeChatClearedThroughUtcTicks <= cutoff) IslandWeChatClearedThroughUtcTicks = 0;
                if (IslandCodexClearedThroughUtcTicks <= cutoff) IslandCodexClearedThroughUtcTicks = 0;
                if (IslandSourceClearedThroughUtcTicks != null)
                {
                    var newer = IslandSourceClearedThroughUtcTicks.Where(entry => entry.Value > cutoff).ToDictionary(entry => entry.Key,entry => entry.Value);
                    IslandSourceClearedThroughUtcTicks = newer.Count == 0 ? null : newer;
                }
                return;
            }
            var updated = IslandSourceClearedThroughUtcTicks == null ? new Dictionary<string,long>() :
                new Dictionary<string,long>(IslandSourceClearedThroughUtcTicks);
            long previous;
            updated.TryGetValue(sourceKey,out previous);
            updated[sourceKey] = Math.Max(previous,cutoff);
            IslandSourceClearedThroughUtcTicks = updated;
        }

        internal long IslandNoticeCutoff(IslandNotice notice)
        {
            long cutoff = IslandClearedThroughUtcTicks, sourceCutoff;
            if (IslandSourceClearedThroughUtcTicks != null && IslandSourceClearedThroughUtcTicks.TryGetValue(notice.SourceKey,out sourceCutoff))
                cutoff = Math.Max(cutoff,sourceCutoff);
            if (notice.TaskbarSourceKey != null && IslandSourceClearedThroughUtcTicks != null &&
                IslandSourceClearedThroughUtcTicks.TryGetValue(notice.TaskbarSourceKey,out sourceCutoff))
                cutoff = Math.Max(cutoff,sourceCutoff);

            // Honor clears saved by versions that stored these two apps separately.
            string id = notice.AppId ?? "";
            var ignoreCase = StringComparison.OrdinalIgnoreCase;
            if (IslandCodexClearedThroughUtcTicks > cutoff && (String.Equals(notice.Source,"Codex",ignoreCase) ||
                id.StartsWith("OpenAI.Codex",ignoreCase))) cutoff = IslandCodexClearedThroughUtcTicks;
            if (IslandWeChatClearedThroughUtcTicks > cutoff && (notice.Source == "微信" ||
                String.Equals(notice.Source,"WeChat",ignoreCase) || String.Equals(notice.Source,"Weixin",ignoreCase) ||
                id.StartsWith("Tencent.WeChat",ignoreCase) || id.StartsWith("Tencent.Weixin",ignoreCase) ||
                id.EndsWith("\\Weixin.exe",ignoreCase) || id.EndsWith("\\WeChat.exe",ignoreCase))) cutoff = IslandWeChatClearedThroughUtcTicks;
            return cutoff;
        }

        internal static bool IsValidShortcut(uint modifiers, uint key)
        {
            bool functionKey = key >= 0x70 && key <= 0x87;
            return modifiers <= 15 && key > 0 && key < 255 && key != 0x7B &&
                (modifiers != 0 || (functionKey && key != 0x74)); // Plain F5 opens settings inside the panel.
        }

        public static Preferences Default()
        {
            return new Preferences { Modifiers = 3, Key = 32, EverythingInstance = "" };
        }
    }

    [DataContract]
    public sealed class LibraryData
    {
        internal LibraryData Copy() { return (LibraryData)MemberwiseClone(); }
        [DataMember(EmitDefaultValue=false)] public int CollectionVersion { get; set; }
        [DataMember] public List<AppEntry> Entries { get; set; }
        [DataMember(EmitDefaultValue=false)] public List<AppEntry> LegacyUnconfirmed { get; set; }
        [DataMember] public Preferences Settings { get; set; }
        [DataMember(EmitDefaultValue=false)] public List<string> CategoryOrder { get; set; }
    }

    internal sealed class LibraryStore
    {
        private readonly string file;
        private bool recovered;
        private readonly DataContractJsonSerializer serializer = new DataContractJsonSerializer(typeof(LibraryData));
        public string Warning { get; private set; }

        public LibraryStore(string folder) { file = Path.Combine(folder, "library.json"); }

        public LibraryData Load()
        {
            Warning = null;
            recovered = false;
            var current = ReadLibrary();
            if (current == null) return new LibraryData { Entries = new List<AppEntry>(), Settings = Preferences.Default() };

            // Comparing installed applications touches files outside the library.
            // An inaccessible installation must never select an older or empty library.
            int previousCount = current.Entries.Count;
            bool repaired = false;
            try
            {
                if (!recovered)
                    repaired = DockShortcuts.Repair(current, new[] { Environment.SpecialFolder.Programs,
                        Environment.SpecialFolder.CommonPrograms }.Select(Environment.GetFolderPath));
                current.Entries = ApplicationCopy.Unique(current.Entries, true);
            }
            catch (Exception error)
            {
                if (!CanRecover(error)) throw;
                Warning += "部分软件无法检查，已保留全部收纳项。";
                return current;
            }
            if (!recovered && (repaired || current.CollectionVersion == 0 || current.Entries.Count < previousCount))
            {
                try { Save(current); }
                catch (Exception error)
                {
                    if (!CanRecover(error)) throw;
                    Warning = "已读取收纳项，保存整理后的收纳库时遇到问题。" + error.Message;
                }
            }
            return current;
        }

        private LibraryData ReadLibrary()
        {
            if (!File.Exists(file) && !File.Exists(file + ".bak")) return null;
            try { return Read(file); }
            catch (Exception error)
            {
                if (!CanRecover(error)) throw;
                recovered = true;
            }
            try
            {
                var backup = Read(file + ".bak");
                Warning = "主收纳库无法读取，已打开上一次备份。";
                return backup;
            }
            catch (Exception error)
            {
                if (!CanRecover(error)) throw;
                Warning = "收纳库和备份都无法读取。首次保存时会另存原文件。";
                return null;
            }
        }

        private static bool CanRecover(Exception error)
        {
            return error is SerializationException || error is IOException || error is UnauthorizedAccessException;
        }

        private LibraryData Read(string source)
        {
            using (var stream = File.OpenRead(source))
            {
                var data = LibraryWallpaper.Read(serializer,stream);
                if (data == null || data.Entries == null) throw new SerializationException("收纳库格式不正确。");
                data.Entries = data.Entries.Where(entry => entry != null && !String.IsNullOrWhiteSpace(entry.Target) &&
                    !String.IsNullOrWhiteSpace(entry.Name)).ToList();
                foreach (var entry in data.Entries) entry.Category = entry.Category ?? "";
                if (data.CollectionVersion == 0)
                {
                    // Early versions mixed discovered paths and confirmed imports in Entries.
                    // A later launch alone does not prove that the user chose to collect the app.
                    var byConfirmation = data.Entries.ToLookup(entry => entry.KeepOnPanel ||
                        !String.IsNullOrWhiteSpace(entry.Category) || !String.IsNullOrEmpty(entry.IconPng));
                    data.Entries = byConfirmation[true].ToList();
                    var unconfirmed = byConfirmation[false].ToList();
                    if (unconfirmed.Count > 0) data.LegacyUnconfirmed = unconfirmed;
                }
                if (data.Settings == null) data.Settings = Preferences.Default();
                else if (!Preferences.IsValidShortcut(data.Settings.Modifiers, data.Settings.Key))
                {
                    var defaults = Preferences.Default();
                    data.Settings.Key = defaults.Key;
                    data.Settings.Modifiers = defaults.Modifiers;
                }
                data.Settings.EverythingInstance = data.Settings.EverythingInstance ?? "";
                return data;
            }
        }

        private readonly object commit = new object();
        private int historyVersion;
        private Task history = Task.FromResult(0);

        // The dispatcher owns the live collection. Only launch metadata changes in
        // place. Settings edits replace the saved preferences and their lists.
        internal Task SaveHistory(LibraryData data)
        {
            var snapshot = data.Copy();
            snapshot.Entries = data.Entries.Select(item => item.Clone()).ToList();
            snapshot.Settings = data.Settings.Copy();
            int version = Interlocked.Increment(ref historyVersion);
            // At most one history writer. Skip queued snapshots superseded by
            // later launches or a successful settings/collection edit.
            history = history.ContinueWith(previous =>
            {
                if (version != Volatile.Read(ref historyVersion)) return;
                Write(snapshot, version);
            }, TaskScheduler.Default);
            return history;
        }

        internal Task PendingHistory { get { return history; } }

        public void Save(LibraryData data) { Write(data, null); }

        private void Write(LibraryData data, int? version)
        {
            data.CollectionVersion = 1;
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            string temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
                {
                    LibraryWallpaper.Write(new DataContractJsonSerializer(typeof(LibraryData)),stream,data);
                    stream.Flush(true);
                }
                // A foreground save may finish while an older snapshot is flushing.
                // Only the atomic replacement needs to be serialized.
                lock (commit)
                {
                    if (version.HasValue && version.Value != Volatile.Read(ref historyVersion)) return;
                    string backup = recovered ? file + ".recovered-" + Guid.NewGuid().ToString("N") : file + ".bak";
                    if (File.Exists(file)) File.Replace(temporary, file, backup);
                    else File.Move(temporary, file);
                    recovered = false;
                    if (!version.HasValue) Interlocked.Increment(ref historyVersion);
                }
            }
            finally
            {
                if (File.Exists(temporary)) try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
    }
}
