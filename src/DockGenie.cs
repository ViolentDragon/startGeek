using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace Qige
{
    // A single owner survives Dock recreation. Only this worker opens the package,
    // starts the player and writes its pipe. The UI thread never waits on a window.
    internal sealed class DockGenie : IDisposable
    {
        private readonly object gate=new object();
        private string layout,options,click;
        private bool busy,disposed;
        private Process player;
        private string installed;

        internal void Update(string nextLayout,string nextOptions,string activation=null)
        {
            lock (gate)
            {
                if (disposed) return;
                layout=nextLayout;
                options=nextOptions;
                if (activation!=null || options==null) click=activation;
                Schedule();
            }
        }

        private void Schedule()
        {
            if (busy) return;
            busy=true;
            Task.Run((Action)Run);
        }

        private string sentLayout,sentOptions;
        private void Run()
        {
            while (true)
            {
                string positions,settings,activation;
                lock (gate)
                {
                    positions=layout;
                    settings=options;
                    activation=click;
                    click=null;
                }
                try
                {
                    if (settings==null) Stop();
                    else
                    {
                        if (player!=null && player.HasExited) Stop();
                        if (player==null)
                        {
                            if (installed==null) installed=Install(Path.Combine(
                                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Qige","Genie"));
                            if (installed!=null)
                            {
                                lock (gate) { if (disposed || options==null) continue; }
                                player=Process.Start(new ProcessStartInfo {
                                    FileName=Path.Combine(installed,"GeniePlayer.exe"),
                                    WorkingDirectory=installed,UseShellExecute=false,
                                    RedirectStandardInput=true,CreateNoWindow=true
                                });
                                player.StandardInput.AutoFlush=true;
                            }
                        }
                        if (player!=null)
                        {
                            if (sentLayout!=positions) player.StandardInput.WriteLine(positions);
                            if (sentOptions!=settings) player.StandardInput.WriteLine(settings);
                            if (activation!=null) player.StandardInput.WriteLine(activation);
                            sentLayout=positions;
                            sentOptions=settings;
                        }
                    }
                }
                catch (Exception ex)
                {
                    Trace.WriteLine("Dock genie: "+ex.Message);
                    Stop();
                }
                lock (gate)
                {
                    if (positions!=layout || settings!=options || click!=null) continue;
                    busy=false;
                    return;
                }
            }
        }

        private void Stop()
        {
            if (player==null) return;
            // EOF lets the native runtime finish any window handoff and stop both hosts.
            using (var old=player)
            {
                player=null;
                installed=null;
                sentLayout=sentOptions=null;
                try { old.StandardInput.Close(); }
                catch (IOException) {}
                try { old.WaitForExit(12000); }
                catch (InvalidOperationException) {}
            }
        }

        public void Dispose()
        {
            lock (gate)
            {
                if (disposed) return;
                disposed=true;
                options=click=null;
                Schedule();
            }
        }

        private static string Hash(Stream input)
        {
            using (var digest=SHA256.Create()) return BitConverter.ToString(digest.ComputeHash(input)).Replace("-","");
        }

        // Windows tracks desktop animation modules by full path. Reuse the first
        // installation across upgrades instead of registering a new path per ZIP.
        private static string InstallationDirectory(string root)
        {
            Directory.CreateDirectory(root);
            var current=Path.Combine(root,"current");
            if (Directory.Exists(current)) return current;
            var record=Path.Combine(root,"installation.txt");
            var name=File.Exists(record) ? File.ReadAllText(record).Trim() : "";
            if (IsLegacyName(name)) return Path.Combine(root,name);

            // v3.2.39 and v3.2.40 used the first 24 hex digits of the archive hash.
            var first=new DirectoryInfo(root).GetDirectories()
                .Where(d=>IsLegacyName(d.Name) && (d.Attributes&FileAttributes.ReparsePoint)==0 &&
                    File.Exists(Path.Combine(d.FullName,"GeniePlayer.exe")) &&
                    File.Exists(Path.Combine(d.FullName,"LumeMinimizeHost64.exe")))
                .OrderBy(d=>d.CreationTimeUtc).FirstOrDefault();
            if (first==null) return current;
            File.WriteAllText(record,first.Name);
            return first.FullName;
        }

        private static bool IsLegacyName(string name)
        {
            return name.Length==24 && name.All(c=>(c>='0' && c<='9') || (c>='A' && c<='F'));
        }

        // Only the embedded archive is trusted. Verify the entire unpacked distribution
        // against that archive before reuse, including the corresponding source bundle.
        internal static string Install(string root)
        {
            if (!Environment.Is64BitOperatingSystem) return null;
            using (var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Genie.zip"))
            {
                if (stream==null) return null;
                string directory=InstallationDirectory(root);
                using (var zip=new ZipArchive(stream,ZipArchiveMode.Read))
                {
                    var retained=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    if (Directory.Exists(directory))
                    {
                        if (Matches(zip,directory)) return directory;
                        if ((File.GetAttributes(directory)&FileAttributes.ReparsePoint)!=0)
                            throw new IOException("Unexpected animation directory link.");
                        // A desktop app may still hold a mapped animation library after
                        // the player exits. Retain only exact matches at the original path.
                        foreach (string file in Directory.GetFiles(directory))
                        {
                            if (file.EndsWith(".dll",StringComparison.OrdinalIgnoreCase) &&
                                MatchesFile(zip.GetEntry(Path.GetFileName(file)),file))
                            {
                                retained.Add(Path.GetFileName(file));
                                continue;
                            }
                            if (file.EndsWith(".exe",StringComparison.OrdinalIgnoreCase) ||
                                file.EndsWith(".dll",StringComparison.OrdinalIgnoreCase))
                                using (File.Open(file,FileMode.Open,FileAccess.ReadWrite,FileShare.None)) {}
                        }
                    }
                    var stage=directory+".tmp-"+Guid.NewGuid().ToString("N");
                    foreach (var entry in zip.Entries)
                    {
                        var path=EntryPath(stage,entry);
                        Directory.CreateDirectory(Path.GetDirectoryName(path));
                        using (var input=entry.Open())
                        using (var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write))
                            input.CopyTo(output);
                    }
                    if (!Matches(zip,stage)) throw new InvalidDataException("Incomplete animation package.");
                    string backup=directory+".previous-"+Guid.NewGuid().ToString("N");
                    if (retained.Count!=0)
                    {
                        ReplaceAroundLibraries(zip,directory,stage,backup,retained);
                        return directory;
                    }
                    if (Directory.Exists(directory)) Directory.Move(directory,backup);
                    try { Directory.Move(stage,directory); }
                    catch
                    {
                        if (!Directory.Exists(directory) && Directory.Exists(backup)) Directory.Move(backup,directory);
                        throw;
                    }
                    return directory;
                }
            }
        }

        private static void ReplaceAroundLibraries(ZipArchive zip,string directory,string stage,string backup,
            HashSet<string> retained)
        {
            Directory.CreateDirectory(backup);
            var undo=new Stack<Action>();
            Action<string,string> move=(from,folder)=>{
                string to=Path.Combine(folder,Path.GetFileName(from));
                Action<string,string> rename=Directory.Exists(from) ?
                    (Action<string,string>)Directory.Move : File.Move;
                rename(from,to);
                undo.Push(()=>rename(to,from));
            };
            try
            {
                foreach (string item in Directory.GetFileSystemEntries(directory))
                    if (!retained.Contains(Path.GetFileName(item))) move(item,backup);
                // The new copies of the unchanged DLLs complete the previous package.
                foreach (string item in Directory.GetFileSystemEntries(stage))
                    move(item,retained.Contains(Path.GetFileName(item)) ? backup : directory);
                if (!Matches(zip,directory)) throw new InvalidDataException("Animation update verification failed.");
                Directory.Delete(stage);
            }
            catch
            {
                while (undo.Count!=0) undo.Pop()();
                throw;
            }
        }

        private static string EntryPath(string directory,ZipArchiveEntry entry)
        {
            string path=Path.GetFullPath(Path.Combine(directory,entry.FullName));
            if (!path.StartsWith(directory+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Unexpected animation resource path.");
            return path;
        }

        private static bool Matches(ZipArchive zip,string directory)
        {
            if ((File.GetAttributes(directory)&FileAttributes.ReparsePoint)!=0 ||
                Directory.GetFiles(directory).Length!=zip.Entries.Count(e=>e.FullName.IndexOfAny(new[]{'/','\\'})<0))
                return false;
            foreach (var entry in zip.Entries)
                if (!MatchesFile(entry,EntryPath(directory,entry))) return false;
            return true;
        }

        private static bool MatchesFile(ZipArchiveEntry entry,string path)
        {
            var file=new FileInfo(path);
            if (entry==null || !file.Exists || file.Length!=entry.Length ||
                (file.Attributes&FileAttributes.ReparsePoint)!=0) return false;
            using (var cached=File.OpenRead(path))
            using (var original=entry.Open())
                return Hash(cached)==Hash(original);
        }
    }
}
