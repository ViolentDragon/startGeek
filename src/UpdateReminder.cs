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
        private readonly DispatcherTimer timer=new DispatcherTimer(DispatcherPriority.Background);
        private readonly string file,sourceFile;
        private readonly Func<CancellationToken,Task<UpdateRelease>> check;
        private readonly Action<UpdateRelease,DateTimeOffset?> received;
        private readonly Func<DateTimeOffset> now;
        private CancellationTokenSource request;
        private Task<UpdateRelease> pending;
        private DateTime checkedDay;
        private bool enabled,disposed;

        internal UpdateRelease Latest { get; private set; }
        internal DateTimeOffset? Arrival { get; private set; }
        internal UpdateSource Source { get; private set; }

        internal UpdateReminder(string directory,Func<CancellationToken,Task<UpdateRelease>> check,
            Action<UpdateRelease,DateTimeOffset?> received,Func<DateTimeOffset> now=null)
        {
            sourceFile=Path.Combine(directory,"update-source.txt");
            file=Path.Combine(directory,"update-reminder.txt");
            this.check=check ?? (token=>AppUpdate.Check(token,AppUpdate.CurrentVersion,Source));
            this.received=received;
            this.now=now ?? (()=>DateTimeOffset.Now);
            try
            {
                if(File.Exists(sourceFile))
                {
                    UpdateSource selected;
                    if(Enum.TryParse(File.ReadAllText(sourceFile),out selected) && Enum.IsDefined(typeof(UpdateSource),selected))
                        Source=selected;
                }
                if(File.Exists(file))
                {
                    string[] lines=File.ReadAllLines(file);
                    Version version; long size;
                    if(lines.Length>=10 && lines.Length<=12 ? lines[9]==Source.ToString() : Source==UpdateSource.Auto && (lines.Length==6 || lines.Length==9))
                    {
                        // Keep the package metadata for About. Check dates and notification arrivals
                        // belong to this process so even a same-day restart checks again.
                        long deltaSize=0;
                        bool sameBase=lines.Length>=9 && lines[6]==AppUpdate.CurrentVersion.ToString(3);
                        if(sameBase)
                            Int64.TryParse(lines[7],NumberStyles.None,CultureInfo.InvariantCulture,out deltaSize);
                        if(Version.TryParse(lines[3],out version) && Int64.TryParse(lines[4],NumberStyles.None,CultureInfo.InvariantCulture,out size))
                            Latest=AppUpdate.FromMetadata(version,size,lines[5],deltaSize,deltaSize>0 ? lines[8] : null,
                                separate:lines.Length>=11 && lines[10]=="qige-updates");
                        if(Latest!=null)
                        {
                            const string prefix="product:";
                            if(lines.Length==12 && lines[11].StartsWith(prefix,StringComparison.Ordinal))
                            {
                                try { Latest.Changes=System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(lines[11].Substring(prefix.Length))); }
                                catch(FormatException) {}
                            }
                            AppUpdate.Route(Latest,Source);
                        }
                    }
                }
            }
            catch(IOException){}
            catch(UnauthorizedAccessException){}
            timer.Tick+=async (sender,args)=>await CheckNow();
        }

        internal void SelectSource(UpdateSource source)
        {
            if(source==Source) return;
            if(!Enum.IsDefined(typeof(UpdateSource),source)) throw new ArgumentOutOfRangeException("source");
            Directory.CreateDirectory(Path.GetDirectoryName(sourceFile));
            File.WriteAllText(sourceFile,source.ToString());
            Source=source;
            var old=request;
            request=null;
            pending=null;
            if(old!=null) old.Cancel();
            checkedDay=default(DateTime);
            Latest=null;
            Arrival=null;
            received(null,null);
            Schedule();
        }

        internal void SetEnabled(bool value)
        {
            if(disposed || enabled==value) return;
            enabled=value;
            timer.Stop();
            if(enabled) Schedule();
        }

        private void Schedule(bool retry=false)
        {
            if(!enabled || disposed || request!=null) return;
            var local=now().LocalDateTime;
            timer.Interval=checkedDay==local.Date ? local.Date.AddDays(1)-local+FirstCheck :
                retry ? TimeSpan.FromMinutes(5) : FirstCheck;
            timer.Start();
        }

        internal async Task CheckNow()
        {
            if(disposed || !enabled || request!=null) return;
            timer.Stop();
            var today=now().LocalDateTime.Date;
            if(checkedDay==today) { Schedule();return; }
            try { await CheckRelease(CancellationToken.None); }
            catch(Exception) { } // Startup and daily checks must not interrupt the desktop.
        }

        internal async Task<UpdateRelease> CheckRelease(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if(disposed) throw new ObjectDisposedException("UpdateReminder");
            if(pending!=null)
            {
                // A manual check can join a startup check. Cancelling the UI only stops its wait.
                var cancelled=new TaskCompletionSource<UpdateRelease>();
                using(token.Register(()=>cancelled.TrySetCanceled()))
                {
                    var result=await Task.WhenAny(pending,cancelled.Task);
                    return await result;
                }
            }
            timer.Stop();
            using(var cancellation=CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                request=cancellation;
                try
                {
                    pending=check(cancellation.Token);
                    var release=await pending;
                    cancellation.Token.ThrowIfCancellationRequested();
                    if(release==null) throw new InvalidDataException("未获取到版本信息。");
                    var time=now();
                    checkedDay=time.LocalDateTime.Date;
                    if(release.Version<=AppUpdate.CurrentVersion) Arrival=null;
                    else if(!Arrival.HasValue || Latest.Version!=release.Version) Arrival=time;
                    Latest=release;
                    Remember();
                    received(Latest,Arrival);
                    return release;
                }
                finally
                {
                    if(request==cancellation)
                    {
                        pending=null;
                        request=null;
                        Schedule(retry:true);
                    }
                }
            }
        }

        private void Remember()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                string temporary=file+".tmp";
                var delta=Latest.Delta;
                File.WriteAllLines(temporary,new[]{checkedDay.ToString("yyyyMMdd",CultureInfo.InvariantCulture),
                    Arrival.HasValue ? Latest.Version.ToString(3) : "",Arrival.GetValueOrDefault().UtcDateTime.Ticks.ToString(CultureInfo.InvariantCulture),
                    Latest.Version.ToString(3),Latest.Size.ToString(CultureInfo.InvariantCulture),
                    Latest.Hash,AppUpdate.CurrentVersion.ToString(3),
                    delta==null ? "0" : delta.Size.ToString(CultureInfo.InvariantCulture),delta==null ? "" : delta.Hash,Source.ToString(),
                    Latest.SeparateUpdates ? "qige-updates" : "",
                    "product:"+Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(Latest.Changes ?? ""))});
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
