using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Qige
{
    // One shell subscription, one Windows feed and one read history, even without an island window.
    internal sealed class NoticeMonitor : IDisposable
    {
        internal readonly IslandNoticeHistory History;
        internal readonly IslandTaskbarNotices Taskbar;
        internal readonly List<IslandNotice> Toasts=new List<IslandNotice>();
        internal readonly List<IslandNotice> Calendar=new List<IslandNotice>();
        internal readonly DispatcherTimer Poll=new DispatcherTimer { Interval=TimeSpan.FromSeconds(6) };
        internal event Action Changed;
        internal string Status { get; private set; }
        internal bool CanRequest { get; private set; }
        private IslandNotifications feed;
        private bool reading,requesting,includeBody,refreshQueued;
        private int generation,notifiedGeneration=-1,notifiedHistory;
        private DateTime notifiedDay;

        internal NoticeMonitor(string directory)
        {
            History=new IslandNoticeHistory(directory);
            Taskbar=new IslandTaskbarNotices(History.IsRead);
            Taskbar.Changed+=Notify;
            Poll.Tick+=async (s,e)=>await Refresh();
        }

        internal void Start(WindowEvents source,bool showBody)
        {
            if(Poll.IsEnabled && includeBody==showBody) return;
            generation++;
            includeBody=showBody;
            if(!includeBody)
                foreach(var notice in Toasts) notice.Title=notice.Message="";
            Taskbar.Listen(source);
            Poll.Start();
            QueueRefresh();
        }

        private void QueueRefresh()
        {
            if(refreshQueued || !Poll.IsEnabled || Poll.Dispatcher.HasShutdownStarted) return;
            refreshQueued=true;
            Poll.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(async ()=>{
                refreshQueued=false;
                await Refresh();
            }));
        }

        internal List<IslandNotice> Snapshot()
        {
            var live=Taskbar.Merge(Toasts);
            return Calendar.Count==0 ? live : Calendar.Concat(live).OrderByDescending(item=>item.Created).ToList();
        }

        internal void Notify()
        {
            notifiedDay=DateTime.Today;
            notifiedGeneration=generation;
            notifiedHistory=History.Revision;
            var changed=Changed;
            if(changed!=null) changed();
        }

        internal async Task RequestAccess()
        {
            if(requesting || feed==null) return;
            requesting=true;
            try { await feed.RequestAccess(); }
            catch(Exception) { Status="无法申请通知权限。可打开系统通知中心查看。"; }
            finally { requesting=false; }
            await Refresh();
        }

        internal static bool SameToasts(List<IslandNotice> current,List<IslandNotice> next)
        {
            if(current.Count!=next.Count) return false;
            for(int i=0;i<current.Count;i++)
            {
                var a=current[i]; var b=next[i];
                if(a.Id!=b.Id || a.Created!=b.Created || a.AppId!=b.AppId || a.Source!=b.Source ||
                    a.Title!=b.Title || a.Message!=b.Message) return false;
            }
            return true;
        }

        private async Task Refresh()
        {
            if(reading || requesting || !Poll.IsEnabled) return;
            reading=true;
            int version=generation;
            var previous=Status;
            bool permission=CanRequest,changed=false;
            try
            {
                if(feed==null) feed=new IslandNotifications();
                string status=feed.AccessStatus();
                CanRequest=status=="Unspecified";
                if(status=="Allowed")
                {
                    var snapshot=await feed.Read(includeBody);
                    if(version!=generation) return;
                    Status=null;
                    changed=!SameToasts(Toasts,snapshot);
                    if(changed || notifiedGeneration!=version || notifiedHistory!=History.Revision)
                        History.RetainToasts(snapshot.Concat(Calendar));
                    if(changed)
                    {
                        Toasts.Clear();
                        Toasts.AddRange(snapshot);
                    }
                }
                else
                {
                    Status=CanRequest ? "授权后可以查看 Windows 通知。" :
                        status=="Denied" ? "Windows 通知权限未开启。" : "当前系统无法读取 Windows 通知。";
                    changed=Toasts.Count!=0;
                    Toasts.Clear();
                }
            }
            catch(Exception)
            {
                if(version!=generation) return;
                Status="暂时无法读取 Windows 通知。可打开系统通知中心查看。";
                CanRequest=false;
                changed=Toasts.Count!=0;
                Toasts.Clear();
            }
            finally
            {
                reading=false;
                if(version!=generation) QueueRefresh();
            }
            // Preserve icon rows, animation state and category selection between identical polls.
            if(changed || permission!=CanRequest || previous!=Status || notifiedGeneration!=version ||
                notifiedHistory!=History.Revision || notifiedDay!=DateTime.Today) Notify();
        }

        internal void Stop()
        {
            generation++;
            Poll.Stop();
            Taskbar.Stop();
        }

        public void Dispose()
        {
            Stop();
            Taskbar.Changed-=Notify;
            Changed=null;
        }
    }
}
