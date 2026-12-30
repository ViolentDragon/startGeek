using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace Qige
{
    internal sealed class AndroidPhoneTools
    {
        internal const string Version = "5.0.1";
        // Automatic USB discovery and the manual window use separate instances
        // but share the installed files. Do not hash while another repair swaps them.
        private static readonly SemaphoreSlim preparing=new SemaphoreSlim(1,1);
        private readonly string package;
        private readonly Func<string, Stream> openResource;
        internal string DirectoryPath { get; private set; }

        internal AndroidPhoneTools() : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "QigeLauncher", "PhoneTools")) { }

        internal AndroidPhoneTools(string root, Func<string, Stream> openResource = null)
        {
            string native = Environment.GetEnvironmentVariable("PROCESSOR_ARCHITEW6432") ??
                Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE");
            string platform = string.Equals(native, "ARM64", StringComparison.OrdinalIgnoreCase) ? "winarm64" :
                Environment.Is64BitOperatingSystem ? "win64" : "win32";
            package = "scrcpy-" + platform + "-v" + Version;
            DirectoryPath = Path.Combine(root, package);
            this.openResource = openResource ?? typeof(AndroidPhoneTools).Assembly.GetManifestResourceStream;
        }

        internal async Task Prepare(CancellationToken token)
        {
            await preparing.WaitAsync(token).ConfigureAwait(false);
            try
            {
                await Task.Run(()=>PreparePackage(token),token).ConfigureAwait(false);
            }
            finally { preparing.Release(); }
        }

        private void PreparePackage(CancellationToken token)
        {
            using (var stream = openResource(package + ".zip"))
            {
                if (stream == null) throw new InvalidDataException("启格文件缺少内置投屏引擎，请重新获取完整的 Qige.exe。");
                using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
                {
                    Directory.CreateDirectory(DirectoryPath);
                    foreach (var entry in zip.Entries)
                    {
                        token.ThrowIfCancellationRequested();
                        if (entry.Name.Length == 0) continue;
                        if (entry.FullName != package + "/" + entry.Name || entry.Name != Path.GetFileName(entry.Name))
                            throw new InvalidDataException("内置投屏引擎目录无效。");
                        PrepareFile(entry, Path.Combine(DirectoryPath, entry.Name), token);
                    }
                }
            }
        }

        private static bool Matches(ZipArchiveEntry entry, string path)
        {
            var file = new FileInfo(path);
            if (!file.Exists || file.Length != entry.Length) return false;
            using (var expected = entry.Open())
            using (var hash = SHA256.Create())
                return hash.ComputeHash(expected).SequenceEqual(UpdateEngine.FileDigest(path, FileShare.Read | FileShare.Delete));
        }

        private static void PrepareFile(ZipArchiveEntry entry, string path, CancellationToken token)
        {
            if (Matches(entry, path)) return;
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var input = entry.Open())
                using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    input.CopyTo(output);
                token.ThrowIfCancellationRequested();
                try
                {
                    if (File.Exists(path)) File.Replace(temp, path, null);
                    else File.Move(temp, path);
                }
                catch (IOException)
                {
                    // Another process may have just prepared the same file.
                    if (!Matches(entry, path)) throw;
                }
            }
            finally { File.Delete(temp); }
        }
    }
}
