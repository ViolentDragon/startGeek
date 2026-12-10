using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Qige
{
    internal sealed class AndroidPhoneSession
    {
        private readonly string tools;

        internal AndroidPhoneSession(string directory) { tools = directory; }

        internal static string Endpoint(string input)
        {
            const string octet = @"(?:0|[1-9][0-9]{0,2})";
            var match = Regex.Match((input ?? "").Trim(), @"\A(?:\[([0-9a-fA-F:.]+(?:%[0-9]+)?)\]|(" +
                octet + @"(?:\." + octet + @"){3})):([0-9]{1,5})\z");
            IPAddress address;
            int port;
            string host = match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
            if (!match.Success || !IPAddress.TryParse(host, out address) ||
                !int.TryParse(match.Groups[3].Value, NumberStyles.None, CultureInfo.InvariantCulture, out port) || port < 1 || port > 65535 ||
                (match.Groups[1].Success != (address.AddressFamily == AddressFamily.InterNetworkV6)))
                throw new ArgumentException("请输入手机显示的 IP 和端口，例如 192.168.1.20:37845。");
            return (address.AddressFamily == AddressFamily.InterNetworkV6 ? "[" + address + "]" : address.ToString()) +
                ":" + port.ToString(CultureInfo.InvariantCulture);
        }

        internal async Task Pair(string address, string code, CancellationToken token)
        {
            string endpoint = Endpoint(address);
            if (!Regex.IsMatch(code ?? "", @"\A[0-9]{6}\z")) throw new ArgumentException("请输入手机显示的六位配对码。");
            var result = await Execute("adb.exe", "pair " + endpoint, code, 30000, token).ConfigureAwait(false);
            if (result.Code != 0 || result.Output.IndexOf("Successfully paired", StringComparison.OrdinalIgnoreCase) < 0)
                throw new IOException("配对失败。请重新打开手机的配对弹窗，核对配对端口和新配对码。");
        }

        internal async Task Mirror(string address, Action connected, CancellationToken token)
        {
            string endpoint = Endpoint(address);
            token.ThrowIfCancellationRequested();
            ExceptionDispatchInfo failure = null;
            try
            {
                var link = await Execute("adb.exe", "connect " + endpoint, null, 20000, token).ConfigureAwait(false);
                if (link.Code != 0 || link.Output.IndexOf("connected to " + endpoint, StringComparison.OrdinalIgnoreCase) < 0)
                    throw new IOException("连接失败。请确认已配对、处于同一局域网，并重新核对无线调试主页的连接端口。");
                var state = await Execute("adb.exe", "-s " + endpoint + " get-state", null, 8000, token).ConfigureAwait(false);
                if (state.Code != 0 || !Regex.IsMatch(state.Output, @"(?m)^device\r?$"))
                    throw new IOException("手机未就绪。请在手机上允许调试，必要时重新配对。");
                token.ThrowIfCancellationRequested();
                connected();
                var mirror = await Execute("scrcpy.exe", "--serial=" + endpoint + " --window-title=\"启格 · 手机投屏\"",
                    null, Timeout.Infinite, token).ConfigureAwait(false);
                if (mirror.Code != 0) throw new IOException("投屏已中断。请检查手机连接。" +
                    (mirror.Error.Length == 0 ? "" : "\n" + mirror.Error));
            }
            catch (Exception error) { failure = ExceptionDispatchInfo.Capture(error); }
            // An interrupted adb connect can still finish inside the adb server.
            await Disconnect(endpoint).ConfigureAwait(false);
            if (failure != null) failure.Throw();
        }

        private async Task Disconnect(string address)
        {
            string endpoint = Endpoint(address);
            try { await Execute("adb.exe", "disconnect " + endpoint, null, 5000, CancellationToken.None).ConfigureAwait(false); }
            catch (Win32Exception) { }
            catch (TimeoutException) { }
        }

        private sealed class Result { internal int Code; internal string Output, Error; }

        private Task<Result> Execute(string executable, string arguments, string input, int timeout, CancellationToken token)
        {
            return Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                var start = new ProcessStartInfo(Path.Combine(tools, executable), arguments) {
                    WorkingDirectory = tools, UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardInput = input != null, RedirectStandardOutput = true, RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
                };
                start.EnvironmentVariables["ADB"] = Path.Combine(tools, "adb.exe");
                using (var process = new Process { StartInfo = start })
                {
                    var stdout = new StringBuilder();
                    var stderr = new StringBuilder();
                    var stdoutDone = new TaskCompletionSource<bool>();
                    var stderrDone = new TaskCompletionSource<bool>();
                    process.OutputDataReceived += (s,e) => Append(stdout, e.Data, stdoutDone);
                    process.ErrorDataReceived += (s,e) => Append(stderr, e.Data, stderrDone);
                    process.Start();
                    using (token.Register(() => Stop(process)))
                    {
                        try
                        {
                            process.BeginOutputReadLine();
                            process.BeginErrorReadLine();
                            if (input != null)
                            {
                                process.StandardInput.WriteLine(input);
                                process.StandardInput.Close();
                            }
                            if (!process.WaitForExit(timeout))
                                throw new TimeoutException("手机响应超时，请检查无线调试地址和网络后重试。");
                            token.ThrowIfCancellationRequested();
                            Task.WaitAll(new Task[] { stdoutDone.Task, stderrDone.Task }, 1000);
                            string output, error;
                            lock (stdout) output = stdout.ToString();
                            lock (stderr) error = stderr.ToString().Trim();
                            return new Result { Code = process.ExitCode, Output = output, Error = error };
                        }
                        finally { Stop(process); }
                    }
                }
            }, token);
        }

        private static void Append(StringBuilder buffer, string line, TaskCompletionSource<bool> done)
        {
            if (line == null) { done.TrySetResult(true); return; }
            lock (buffer)
            {
                buffer.AppendLine(line);
                if (buffer.Length > 1200) buffer.Remove(0, buffer.Length - 1200);
            }
        }

        private static void Stop(Process process)
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }
        }
    }
}
