using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Qige
{
    internal sealed partial class AndroidPhoneSession
    {
        private const string ConnectSuffix = "._adb-tls-connect._tcp";

        private static bool IsDeviceId(string id)
        {
            return Regex.IsMatch(id, @"\Aadb-[a-zA-Z0-9._-]{1,100}\z");
        }

        private string ReadLastDevice()
        {
            try
            {
                string id = File.ReadAllText(Path.Combine(Path.GetDirectoryName(tools), "last-wireless-device.txt")).Trim();
                return IsDeviceId(id) ? id : null;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        private void RememberDevice(string id)
        {
            if (!IsDeviceId(id)) return;
            string file = Path.Combine(Path.GetDirectoryName(tools), "last-wireless-device.txt");
            string temp = file + "." + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(temp, id);
                if (File.Exists(file)) File.Replace(temp, file, null);
                else File.Move(temp, file);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            finally { try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        }

        private static string ValidEndpoint(string value)
        {
            try { return Endpoint(value); }
            catch (ArgumentException) { return null; }
        }

        internal static string[] PairedNetworkDevices(string output)
        {
            var devices = new HashSet<string>(StringComparer.Ordinal);
            foreach (string line in output.Split('\n'))
            {
                var row = Regex.Match(line.Trim(), @"^(\S+)\s+device$");
                if (!row.Success) continue;
                string serial = row.Groups[1].Value;
                string service = serial.TrimEnd('.');
                if (service.EndsWith(ConnectSuffix, StringComparison.Ordinal) && IsDeviceId(service.Substring(0, service.Length - ConnectSuffix.Length)))
                    devices.Add(serial);
                else
                {
                    string endpoint = ValidEndpoint(serial);
                    if (endpoint != null) devices.Add(endpoint);
                }
            }
            return devices.ToArray();
        }

        internal async Task<bool> MirrorPaired(Action connected, CancellationToken token)
        {
            string last = ReadLastDevice();
            var timer = Stopwatch.StartNew();
            do
            {
                var list = await Execute("adb.exe", "devices", null, 8000, token, 65536).ConfigureAwait(false);
                if (list.Code != 0 || list.Output.Length >= 65536) throw new IOException("无法读取完整的手机列表，请在「更多选项」中指定手机。");
                string[] devices = PairedNetworkDevices(list.Output);
                string selected = last == null ? null : devices.FirstOrDefault(d => d.TrimEnd('.') == last + ConnectSuffix);
                if (selected == null && last != null)
                {
                    var services = await ReadServices(false, null, last, token).ConfigureAwait(false);
                    if (services.Length == 1)
                    {
                        await Mirror(services[0].Address, connected, token).ConfigureAwait(false);
                        return true;
                    }
                }
                if (selected == null && devices.Length > 1) throw new IOException("发现多个已授权的无线连接，请在「更多选项」中输入目标手机的地址。");
                if (selected == null && devices.Length == 1) selected = devices[0];
                if (selected != null)
                {
                    string service = selected.TrimEnd('.');
                    if (service.EndsWith(ConnectSuffix, StringComparison.Ordinal))
                        RememberDevice(service.Substring(0, service.Length - ConnectSuffix.Length));
                    await StartMirror("--serial=" + selected, connected, token).ConfigureAwait(false);
                    return true;
                }
                await Task.Delay(400, token).ConfigureAwait(false);
            } while (timer.ElapsedMilliseconds < 2200);
            return false;
        }

        private sealed class WirelessService { internal string Id, Address; }

        private async Task<WirelessService[]> ReadServices(bool pairing, string host, string instance, CancellationToken token)
        {
            var list = await Execute("adb.exe", "mdns services", null, 8000, token, 65536).ConfigureAwait(false);
            if (list.Code != 0 || list.Output.Length >= 65536) return new WirelessService[0];
            string service = pairing ? "_adb-tls-pairing._tcp" : "_adb-tls-connect._tcp";
            var found = new Dictionary<string,WirelessService>(StringComparer.OrdinalIgnoreCase);
            foreach (string line in list.Output.Split('\n'))
            {
                var row = Regex.Split(line.Trim(), @"\s+");
                if (row.Length != 3 || row[1].TrimEnd('.') != service || !IsDeviceId(row[0]) || (instance != null && instance != row[0])) continue;
                string endpoint = ValidEndpoint(row[2]);
                if (endpoint != null && (host == null || endpoint.Substring(0, endpoint.LastIndexOf(':')) == host))
                    found[endpoint] = new WirelessService { Id = row[0], Address = endpoint };
            }
            return found.Values.ToArray();
        }

        private async Task<WirelessService> FindService(bool pairing, string host, CancellationToken token)
        {
            var timer = Stopwatch.StartNew();
            do
            {
                var endpoints = await ReadServices(pairing, host, null, token).ConfigureAwait(false);
                if (endpoints.Length > 1)
                    throw new IOException("有多个手机地址可用。请展开「更多选项」，使用目标手机显示的地址。");
                if (endpoints.Length == 1) return endpoints[0];
                await Task.Delay(450, token).ConfigureAwait(false);
            } while (timer.ElapsedMilliseconds < 7000);
            throw new IOException(pairing ? "未发现配对中的手机。请保持手机的配对码弹窗打开后重试，或使用「更多选项」中的手动配对。" :
                "手机已配对。请在「更多选项」中填入无线调试主页的连接地址并投屏。");
        }

        internal async Task PairAndMirror(string code, Action connected, CancellationToken token)
        {
            if (!Regex.IsMatch(code ?? "", @"\A[0-9]{6}\z")) throw new ArgumentException("请输入手机显示的六位配对码。");
            var pair = await FindService(true, null, token).ConfigureAwait(false);
            await Pair(pair.Address, code, token).ConfigureAwait(false);
            string host = pair.Address.Substring(0, pair.Address.LastIndexOf(':'));
            var service = await FindService(false, host, token).ConfigureAwait(false);
            await Mirror(service.Address, () => { RememberDevice(service.Id); connected(); }, token).ConfigureAwait(false);
        }
    }
}
