using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Interop;

namespace Qige
{
    internal sealed class Everything : IDisposable
    {
        private const int CopyDataMessage = 0x004A;
        private const int QueryUnicode = 18;
        private const int FullPath = 4;
        private const int HeaderSize = 20;
        private const int ItemSize = 8;
        public const int Limit = 160;
        private const int CandidateLimit = 800;
        private readonly HwndSource source;
        private int requestId = 10000;
        private TaskCompletionSource<IndexResults> pending;

        public Everything()
        {
            source = new HwndSource(new HwndSourceParameters("Qige.Everything") { WindowStyle = unchecked((int)0x80000000) });
            source.AddHook(OnMessage);
        }

        private static IntPtr Endpoint(string instance)
        {
            const string name = "EVERYTHING_TASKBAR_NOTIFICATION";
            if (!String.IsNullOrEmpty(instance)) return FindWindow(name + "_(" + instance + ")", null);
            IntPtr standard = FindWindow(name, null);
            return standard != IntPtr.Zero ? standard : FindWindow(name + "_(1.5a)", null);
        }

        public static bool IsAvailable(string instance) { return Endpoint(instance) != IntPtr.Zero; }

        public async Task<IndexResults> Search(string query, string instance)
        {
            var target = Endpoint(instance);
            if (target == IntPtr.Zero) return IndexResults.Failed("请先运行 Everything，再点击重试。");

            var completion = new TaskCompletionSource<IndexResults>();
            var previous = pending;
            pending = completion;
            var id = ++requestId;
            if (previous != null) previous.TrySetResult(IndexResults.Failed("搜索已更新。"));
            IntPtr handle = source.Handle;
            var sent = await Task.Run(() => Send(target, handle, id, query));
            if (!sent) completion.TrySetResult(IndexResults.Failed("无法查询 Everything。请检查软件的运行状态和实例设置。"));
            if (await Task.WhenAny(completion.Task, Task.Delay(4500)) != completion.Task)
                completion.TrySetResult(IndexResults.Failed("Everything 响应超时。索引就绪后可重试。"));
            if (pending == completion) pending = null;
            return await completion.Task;
        }

        private static bool Send(IntPtr target, IntPtr handle, int id, string query)
        {
            var payload = Encoding.Unicode.GetBytes(query + '\0');
            var buffer = Marshal.AllocHGlobal(28 + payload.Length);
            try
            {
                Marshal.WriteInt32(buffer, 0, unchecked((int)handle.ToInt64()));
                Marshal.WriteInt32(buffer, 4, id);
                Marshal.WriteInt32(buffer, 8, 0);
                Marshal.WriteInt32(buffer, 12, 0);
                Marshal.WriteInt32(buffer, 16, CandidateLimit);
                Marshal.WriteInt32(buffer, 20, FullPath);
                Marshal.WriteInt32(buffer, 24, 1); // Name ascending.
                Marshal.Copy(payload, 0, IntPtr.Add(buffer, 28), payload.Length);
                var data = new CopyData { Id = new IntPtr(QueryUnicode), Size = 28 + payload.Length, Data = buffer };
                IntPtr reply;
                return SendMessageTimeout(target, CopyDataMessage, handle, ref data, 2, 1500, out reply) != IntPtr.Zero && reply != IntPtr.Zero;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }

        private IntPtr OnMessage(IntPtr hwnd, int message, IntPtr sender, IntPtr argument, ref bool handled)
        {
            if (message != CopyDataMessage || argument == IntPtr.Zero || pending == null) return IntPtr.Zero;
            var data = (CopyData)Marshal.PtrToStructure(argument, typeof(CopyData));
            if (data.Id != new IntPtr(requestId)) return IntPtr.Zero;
            handled = true;
            var completion = pending;
            var results = Decode(data);
            // Finish after returning from WM_COPYDATA so launching another query cannot block the sender.
            source.Dispatcher.BeginInvoke(new Action(() => completion.TrySetResult(results)));
            return new IntPtr(1);
        }

        private static IndexResults Decode(CopyData reply)
        {
            var result = new IndexResults();
            if (reply.Data == IntPtr.Zero || reply.Size < HeaderSize) return IndexResults.Failed("Everything 返回了无法识别的结果。");
            int count = Marshal.ReadInt32(reply.Data, 4);
            int flags = Marshal.ReadInt32(reply.Data, 12);
            if (count < 0 || count > CandidateLimit || reply.Size < HeaderSize + count * ItemSize ||
                (count > 0 && (flags & FullPath) == 0)) return IndexResults.Failed("Everything 返回了无法识别的结果。");
            for (int index = 0; index < count; index++)
            {
                int item = HeaderSize + index * ItemSize;
                if ((Marshal.ReadInt32(reply.Data, item) & 3) != 0) continue;
                int offset = Marshal.ReadInt32(reply.Data, item + 4);
                if (offset < HeaderSize + count * ItemSize || offset > reply.Size - 4) continue;
                int length = Marshal.ReadInt32(reply.Data, offset);
                if (length < 1 || length > (reply.Size - offset - 4) / 2) continue;
                var path = Marshal.PtrToStringUni(IntPtr.Add(reply.Data, offset + 4), length);
                if (AppEntry.IsLaunchFile(path)) result.Paths.Add(path);
            }
            return result;
        }

        public void Dispose()
        {
            if (pending != null) pending.TrySetResult(IndexResults.Failed("搜索已结束。"));
            if (!source.IsDisposed) source.Dispose();
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct CopyData
        {
            public IntPtr Id;
            public int Size;
            public IntPtr Data;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindow(string className, string title);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessageTimeout(IntPtr window, int message, IntPtr sender, ref CopyData data,
            uint flags, uint timeout, out IntPtr result);
    }

    internal sealed class IndexResults
    {
        public List<string> Paths = new List<string>();
        public string Error;

        public static IndexResults Failed(string error) { return new IndexResults { Error = error }; }
    }
}
