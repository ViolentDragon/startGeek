using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Qige
{
    // An accessibility provider or a shell verb can block inside another process. A timeout
    // on an awaiting task would leave the call running and able to change focus later.
    internal static class IslandNoticeWorker
    {
        internal const string Argument = "--island-notice-worker";
        private const int TimeoutMs = 3000;

        internal sealed class Reply
        {
            internal List<IslandConversation> Conversations;
            internal IslandNoticeOpen Opened;
        }

        internal static Task<Reply> Run(IslandNotice notice,bool open,CancellationToken token)
        {
            return Task.Run(() =>
            {
                var result = new Reply();
                if (token.IsCancellationRequested) return result;
                using (var worker = new Process())
                using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    worker.StartInfo = new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,Argument) {
                        UseShellExecute=false, CreateNoWindow=true, RedirectStandardInput=true, RedirectStandardOutput=true
                    };
                    try
                    {
                        worker.Start();
                        using (deadline.Token.Register(() => Stop(worker)))
                        {
                            deadline.CancelAfter(TimeoutMs);
                            if (open) AllowSetForegroundWindow(worker.Id);
                            using (var request = new BinaryWriter(worker.StandardInput.BaseStream))
                            {
                                request.Write(open);
                                request.Write(notice.TargetWindow.ToInt64());
                                request.Write(notice.TargetProcess);
                                request.Write(notice.TargetProcessStarted.Ticks);
                                request.Write(notice.TargetProcessName ?? "");
                                request.Write(notice.AppId ?? "");
                                request.Write(notice.Conversation != null);
                                if (notice.Conversation != null) WriteChat(request,notice.Conversation);
                            }
                            using (var reader = new BinaryReader(worker.StandardOutput.BaseStream))
                            {
                                if (open)
                                {
                                    // First acknowledge native activation, even if selecting a chat later times out.
                                    bool complete;
                                    do
                                    {
                                        complete = reader.ReadBoolean();
                                        result.Opened = (IslandNoticeOpen)reader.ReadByte();
                                    } while (!complete);
                                }
                                else
                                {
                                    int count = reader.ReadInt32();
                                    if (count >= 0 && count <= 16)
                                    {
                                        var list = new List<IslandConversation>();
                                        for (int i=0;i<count;i++) list.Add(ReadChat(reader));
                                        result.Conversations = list;
                                    }
                                }
                            }
                        }
                    }
                    catch (IOException) { } // The deadline or a provider failure may close the pipe early.
                    catch (Win32Exception) { }
                    finally { Stop(worker); }
                    if (deadline.IsCancellationRequested && result.Opened == IslandNoticeOpen.Unavailable)
                        result.Opened = IslandNoticeOpen.TimedOut;
                }
                return result;
            });
        }

        internal static int Serve()
        {
            using (var lifetime = new Timer(s => Environment.Exit(2),null,TimeoutMs + 2000,Timeout.Infinite))
            {
                try { return Task.Run((Func<int>)ProcessRequest).GetAwaiter().GetResult(); }
                catch (Exception) { return 1; }
            }
        }

        private static int ProcessRequest()
        {
            using (var request = new BinaryReader(Console.OpenStandardInput()))
            using (var response = new BinaryWriter(Console.OpenStandardOutput()))
            {
                bool open = request.ReadBoolean();
                var notice = new IslandNotice { TargetWindow=new IntPtr(request.ReadInt64()),TargetProcess=request.ReadUInt32(),
                    TargetProcessStarted=new DateTime(request.ReadInt64()),TargetProcessName=request.ReadString(),AppId=request.ReadString() };
                if (request.ReadBoolean()) notice.Conversation = ReadChat(request);
                if (open)
                {
                    var opened = IslandNoticeActions.Open(notice,() => {
                        response.Write(false);
                        response.Write((byte)IslandNoticeOpen.Application);
                        response.Flush();
                    },IslandNoticeActions.WakeWeChat);
                    response.Write(true);
                    response.Write((byte)opened);
                }
                else
                {
                    var chats = IslandNoticeActions.ReadWeChat(notice);
                    response.Write(chats == null ? -1 : chats.Count);
                    if (chats != null) foreach (var chat in chats) WriteChat(response,chat);
                }
                return 0;
            }
        }

        private static void WriteChat(BinaryWriter writer,IslandConversation chat)
        {
            writer.Write(chat.Name);
            writer.Write(chat.Count);
            writer.Write(chat.RowId);
        }

        private static IslandConversation ReadChat(BinaryReader reader)
        {
            return new IslandConversation(reader.ReadString(),reader.ReadString(),reader.ReadString());
        }

        private static void Stop(Process worker)
        {
            try { if (!worker.HasExited) worker.Kill(); }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }
        }

        [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int processId);
    }
}
