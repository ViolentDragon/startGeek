using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace Qige
{
    internal enum UpdateState { Available, Downloading, Ready, Failed }

    // The launcher owns the verified package, even when the island or About page closes.
    internal sealed class BackgroundUpdate : IDisposable
    {
        private readonly Func<UpdateRelease,CancellationToken,Task<AppUpdate.PreparedUpdate>> download;
        private CancellationTokenSource request;
        private AppUpdate.PreparedUpdate prepared;
        private UpdateRelease release;
        internal UpdateState State { get; private set; }
        internal string Error { get; private set; }
        internal event Action Changed;

        internal BackgroundUpdate(Func<UpdateRelease,CancellationToken,Task<AppUpdate.PreparedUpdate>> download=null)
        {
            this.download=download ?? ((item,token)=>AppUpdate.Download(item,Assembly.GetExecutingAssembly().Location,null,token));
        }

        internal void SetRelease(UpdateRelease next)
        {
            if(release!=null && next!=null && release.Version==next.Version && release.Hash==next.Hash && release.Size==next.Size) return;
            if(request!=null) request.Cancel();
            if(prepared!=null) prepared.Dispose();
            request=null;
            prepared=null;
            release=next;
            State=UpdateState.Available;
            Error=null;
        }

        internal async Task<bool> Prepare()
        {
            if(release==null || release.Version<=AppUpdate.CurrentVersion || request!=null || prepared!=null) return false;
            using(var cancellation=new CancellationTokenSource())
            {
                request=cancellation;
                State=UpdateState.Downloading;
                Error=null;
                if(Changed!=null) Changed();
                try
                {
                    var package=await download(release,cancellation.Token);
                    if(cancellation.IsCancellationRequested) { package.Dispose(); return false; }
                    prepared=package;
                    State=UpdateState.Ready;
                }
                catch(Exception error)
                {
                    if(cancellation.IsCancellationRequested) return false;
                    Error=error.GetBaseException().Message;
                    State=UpdateState.Failed;
                }
                finally
                {
                    if(request==cancellation)
                    {
                        request=null;
                        if(Changed!=null) Changed();
                    }
                }
                return State==UpdateState.Ready;
            }
        }

        internal void Install()
        {
            if(prepared==null) throw new InvalidOperationException("更新包尚未就绪。");
            using(var package=prepared)
            {
                prepared=null;
                try { package.Start(); }
                catch(Exception error)
                {
                    Error=error.GetBaseException().Message;
                    State=UpdateState.Failed;
                    if(Changed!=null) Changed();
                    throw;
                }
            }
        }

        public void Dispose() { SetRelease(null); }
    }
}
