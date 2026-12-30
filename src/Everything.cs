using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;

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
        [UnmanagedFunctionPointer(CallingConvention.Winapi,CharSet=CharSet.Unicode)]
        private delegate IntPtr Locate(string instance,UIntPtr length);
        [UnmanagedFunctionPointer(CallingConvention.Winapi,CharSet=CharSet.Unicode)]
        private delegate int Query(IntPtr target,IntPtr handle,int id,string query,UIntPtr length);
        private delegate int Parse(IntPtr data,int size,[Out] int[] pairs,UIntPtr capacity);
        private static readonly Locate Find=NativeCore.Bind<Locate>("qige_everything_endpoint");
        private static readonly Query Submit=NativeCore.Bind<Query>("qige_everything_send");
        private static readonly Parse Paths=NativeCore.Bind<Parse>("qige_everything_paths");
        private readonly WindowEvents source;
        private int requestId = 10000;
        private TaskCompletionSource<IndexResults> pending;

        public Everything()
        {
            source = new WindowEvents("Qige.Everything");
            source.AddHook(OnMessage);
        }

        private static IntPtr Endpoint(string instance)
        {
            if (Find!=null) return Find(instance,(UIntPtr)(instance==null ? 0 : instance.Length));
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
            if (Submit!=null) return Submit(target,handle,id,query ?? "",(UIntPtr)(query==null ? 0 : query.Length))!=0;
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
            var results = Decode(data.Data,data.Size);
            // Finish after returning from WM_COPYDATA so launching another query cannot block the sender.
            source.Dispatcher.BeginInvoke(new Action(() => completion.TrySetResult(results)));
            return new IntPtr(1);
        }

        internal static IndexResults Decode(IntPtr data,int size)
        {
            var result = new IndexResults();
            if (data == IntPtr.Zero || size < HeaderSize) return IndexResults.Failed("Everything 返回了无法识别的结果。");
            int count = Marshal.ReadInt32(data, 4);
            if (Paths!=null)
            {
                if (count<0 || count>CandidateLimit) return IndexResults.Failed("Everything 返回了无法识别的结果。");
                var pairs=new int[Math.Max(2,count*2)];
                int used=Paths(data,size,pairs,(UIntPtr)pairs.Length);
                if (used<0) return IndexResults.Failed("Everything 返回了无法识别的结果。");
                for (int i=0;i<used;i+=2)
                {
                    var path=Marshal.PtrToStringUni(IntPtr.Add(data,pairs[i]),pairs[i+1]);
                    if (AppEntry.IsLaunchFile(path)) result.Paths.Add(path);
                }
                return result;
            }
            int flags = Marshal.ReadInt32(data, 12);
            if (count < 0 || count > CandidateLimit || size < HeaderSize + count * ItemSize ||
                (count > 0 && (flags & FullPath) == 0)) return IndexResults.Failed("Everything 返回了无法识别的结果。");
            for (int index = 0; index < count; index++)
            {
                int item = HeaderSize + index * ItemSize;
                if ((Marshal.ReadInt32(data, item) & 3) != 0) continue;
                int offset = Marshal.ReadInt32(data, item + 4);
                if (offset < HeaderSize + count * ItemSize || offset > size - 4) continue;
                int length = Marshal.ReadInt32(data, offset);
                if (length < 1 || length > (size - offset - 4) / 2) continue;
                var path = Marshal.PtrToStringUni(IntPtr.Add(data, offset + 4), length);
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
