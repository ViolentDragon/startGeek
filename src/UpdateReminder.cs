using System;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace Qige
{
    internal sealed class UpdateReminder : IDisposable
    {
        private static readonly TimeSpan FirstCheck=TimeSpan.FromSeconds(3);
        private readonly DispatcherTimer timer=new DispatcherTimer(DispatcherPriority.ApplicationIdle);
        private readonly string file;
        private readonly Func<CancellationToken,Task<UpdateRelease>> check;
        private readonly Action<UpdateRelease,DateTimeOffset?> received;
        private readonly Func<DateTimeOffset> now;
        private CancellationTokenSource request;
        private Version reminded;
        private DateTimeOffset remindedAt;
        private DateTime checkedDay;
        private bool enabled,disposed;

        internal UpdateRelease Latest { get; private set; }
        internal DateTimeOffset? Arrival { get; private set; }

        internal UpdateReminder(string directory,Func<CancellationToken,Task<UpdateRelease>> check,
            Action<UpdateRelease,DateTimeOffset?> received,Func<DateTimeOffset> now=null)
        {
            file=Path.Combine(directory,"update-reminder.txt");
            this.check=check;
            this.received=received;
            this.now=now ?? (()=>DateTimeOffset.Now);
            try
            {
                if(File.Exists(file))
                {
                    string[] lines=File.ReadAllLines(file);
                    Version version; long ticks,size;
                    if(lines.Length==6 || lines.Length==9)
                    {
                        DateTime.TryParseExact(lines[0],"yyyyMMdd",CultureInfo.InvariantCulture,DateTimeStyles.None,out checkedDay);
                        if(Version.TryParse(lines[1],out version) && version.Build>=0 && version.Revision<0 &&
                            Int64.TryParse(lines[2],NumberStyles.None,CultureInfo.InvariantCulture,out ticks) && ticks>0 && ticks<=DateTime.MaxValue.Ticks)
                        {
                            reminded=version;
                            remindedAt=new DateTimeOffset(ticks,TimeSpan.Zero);
                        }
                        long deltaSize=0;
                        if(lines.Length==9 && lines[6]==AppUpdate.CurrentVersion.ToString(3))
                            Int64.TryParse(lines[7],NumberStyles.None,CultureInfo.InvariantCulture,out deltaSize);
                        if(Version.TryParse(lines[3],out version) && Int64.TryParse(lines[4],NumberStyles.None,CultureInfo.InvariantCulture,out size))
                            Latest=AppUpdate.FromMetadata(version,size,lines[5],deltaSize,deltaSize>0 ? lines[8] : null);
                        if(Latest!=null && Latest.Version>AppUpdate.CurrentVersion && Latest.Version==reminded) Arrival=remindedAt;
                    }
                }
            }
            catch(IOException){}
            catch(UnauthorizedAccessException){}
            timer.Tick+=async (sender,args)=>await CheckNow();
        }

        internal void SetEnabled(bool value)
        {
            if(disposed || enabled==value) return;
            enabled=value;
            timer.Stop();
            if(enabled)
            {
                if(Latest!=null) received(Latest,Arrival);
                Schedule();
            }
        }

        private void Schedule()
        {
            if(!enabled || disposed || request!=null) return;
            var local=now().LocalDateTime;
            timer.Interval=checkedDay==local.Date ? local.Date.AddDays(1)-local+FirstCheck : FirstCheck;
            timer.Start();
        }

        internal async Task CheckNow()
        {
            if(disposed || !enabled || request!=null) return;
            timer.Stop();
            var today=now().LocalDateTime.Date;
            if(checkedDay==today) { Schedule();return; }
            checkedDay=today;
            Remember();
            using(var cancellation=new CancellationTokenSource())
            {
                request=cancellation;
                try
                {
                    UpdateRelease release=null;
                    try { release=await check(cancellation.Token); }
                    catch(Exception) { } // A background check can retry without interrupting the desktop.
                    if(disposed || cancellation.IsCancellationRequested || release==null) return;
                    Latest=release;
                    Arrival=null;
                    if(release.Version>AppUpdate.CurrentVersion)
                    {
                        if(reminded==null || release.Version>reminded)
                        {
                            reminded=release.Version;
                            remindedAt=now();
                        }
                        if(release.Version==reminded) Arrival=remindedAt;
                    }
                    Remember();
                    received(Latest,Arrival);
                }
                finally
                {
                    request=null;
                    Schedule();
                }
            }
        }

        private void Remember()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                string temporary=file+".tmp";
                var delta=Latest==null ? null : Latest.Delta;
                File.WriteAllLines(temporary,new[]{checkedDay.ToString("yyyyMMdd",CultureInfo.InvariantCulture),
                    reminded==null ? "" : reminded.ToString(3),remindedAt.UtcDateTime.Ticks.ToString(CultureInfo.InvariantCulture),
                    Latest==null ? "" : Latest.Version.ToString(3),Latest==null ? "0" : Latest.Size.ToString(CultureInfo.InvariantCulture),
                    Latest==null ? "" : Latest.Hash,AppUpdate.CurrentVersion.ToString(3),
                    delta==null ? "0" : delta.Size.ToString(CultureInfo.InvariantCulture),delta==null ? "" : delta.Hash});
                if(File.Exists(file)) File.Replace(temporary,file,null);
                else File.Move(temporary,file);
            }
            catch(IOException){}
            catch(UnauthorizedAccessException){}
        }

        public void Dispose()
        {
            disposed=true;
            timer.Stop();
            if(request!=null)request.Cancel();
        }
    }
}
