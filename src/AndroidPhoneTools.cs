using System;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace Qige
{
    internal sealed class AndroidPhoneTools
    {
        internal const string Version = "5.0.1";
        private readonly string root, package, digest;
        internal string DirectoryPath { get { return Path.Combine(root, package); } }
        internal string ArchiveName { get { return package + ".zip"; } }
        internal bool Ready { get { return IsComplete(DirectoryPath); } }

        internal AndroidPhoneTools() : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "QigeLauncher", "PhoneTools")) { }

        internal AndroidPhoneTools(string root)
        {
            this.root = root;
            string native = Environment.GetEnvironmentVariable("PROCESSOR_ARCHITEW6432") ??
                Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE");
            string platform = string.Equals(native, "ARM64", StringComparison.OrdinalIgnoreCase) ? "winarm64" :
                Environment.Is64BitOperatingSystem ? "win64" : "win32";
            package = "scrcpy-" + platform + "-v" + Version;
            digest = platform == "winarm64" ? "16c3fc2068df64946f670e3504b4752073ebae47a416a45b46e79a5ab19c689b" :
                platform == "win64" ? "b12a2c4ee8be317422451fc7dcf8ee20a71b5ea7ef9ad73ddd825a25316227a5" :
                "0cb65ebf1bce892fa4d1502d699af0c7a1a7f24d7febcb9ef72894e3f23fc2ad";
        }

        private static bool IsComplete(string path)
        {
            return File.Exists(Path.Combine(path, "adb.exe")) && File.Exists(Path.Combine(path, "scrcpy.exe")) &&
                File.Exists(Path.Combine(path, "scrcpy-server"));
        }

        internal async Task Install(string localArchive, CancellationToken token)
        {
            if (Ready) return;
            string stage = Path.Combine(root, "setup-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stage);
            try
            {
                string archive = Path.Combine(stage, ArchiveName);
                using (var output = File.Create(archive))
                {
                    if (localArchive != null)
                    {
                        using (var input = File.OpenRead(localArchive))
                            await input.CopyToAsync(output, 81920, token).ConfigureAwait(false);
                    }
                    else
                    {
                        string url = "https://github.com/Genymobile/scrcpy/releases/download/v" + Version + "/" + ArchiveName;
                        using (var http = new HttpClient(new HttpClientHandler { SslProtocols = SslProtocols.Tls12 }))
                        using (var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false))
                        {
                            response.EnsureSuccessStatusCode();
                            using (var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                            using (token.Register(input.Dispose))
                                await input.CopyToAsync(output, 81920, token).ConfigureAwait(false);
                        }
                    }
                }
                await Task.Run(() =>
                {
                    using (var sha = SHA256.Create())
                    using (var input = File.OpenRead(archive))
                    {
                        var actual = BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "");
                        if (!digest.Equals(actual, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException("组件校验失败，请使用官方的 " + ArchiveName + "。");
                    }
                    token.ThrowIfCancellationRequested();
                    ZipFile.ExtractToDirectory(archive, stage);
                    string extracted = Path.Combine(stage, package);
                    if (!IsComplete(extracted)) throw new InvalidDataException("压缩包缺少投屏组件。");
                    token.ThrowIfCancellationRequested();
                    try { Directory.Move(extracted, DirectoryPath); }
                    catch (IOException) { if (!Ready) throw; }
                }, token).ConfigureAwait(false);
            }
            finally
            {
                try { Directory.Delete(stage, true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
