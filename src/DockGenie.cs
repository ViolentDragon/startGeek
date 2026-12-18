using System;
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

        // Only the embedded archive is trusted. Verify the entire unpacked distribution
        // against that archive before reuse, including the corresponding source bundle.
        internal static string Install(string root)
        {
            if (!Environment.Is64BitOperatingSystem) return null;
            using (var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Genie.zip"))
            {
                if (stream==null) return null;
                string directory=Path.Combine(root,Hash(stream).Substring(0,24));
                stream.Position=0;
                using (var zip=new ZipArchive(stream,ZipArchiveMode.Read))
                {
                    if (Directory.Exists(directory))
                    {
                        if (Matches(zip,directory)) return directory;
                        // Never overwrite loaded files or remove a user-modified directory.
                        directory+="-"+Guid.NewGuid().ToString("N");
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
                    Directory.Move(stage,directory);
                    return directory;
                }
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
            {
                string path=EntryPath(directory,entry);
                var file=new FileInfo(path);
                if (!file.Exists || file.Length!=entry.Length || (file.Attributes&FileAttributes.ReparsePoint)!=0) return false;
                using (var cached=File.OpenRead(path))
                using (var original=entry.Open())
                    if (Hash(cached)!=Hash(original)) return false;
            }
            return true;
        }
    }
}
