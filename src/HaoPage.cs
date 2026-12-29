using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;

namespace Qige
{
    // A short-lived system WebView owns the site's sign-in session. No account data is read by Qige.
    internal sealed class HaoPage
    {
        private static bool configured;
        private readonly TaskCompletionSource<bool> completed=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        private CoreWebView2Controller controller;
        private CoreWebView2DownloadOperation operation;
        private string file,detail;
        private bool requested,closed;
        private Window host;
        private IntPtr handle;

        [DllImport("user32.dll")]
        private static extern bool GetClientRect(IntPtr window,out System.Drawing.Rectangle bounds);

        private const string CheckPage=@"(()=>{
            if(document.readyState!=='complete') return 'loading';
            if(document.querySelector('.tr-capsule__ava.is-login')) return 'guest';
            return document.querySelector('.DownButtom') ? 'ready' : 'loading';
        })()";

        internal static bool IsDownload(string uri)
        {
            Uri url;
            if(uri==null) return false;
            if(uri.StartsWith("blob:",StringComparison.Ordinal)) uri=uri.Substring(5);
            return Uri.TryCreate(uri,UriKind.Absolute,out url) && url.Scheme=="https" && url.IsDefaultPort &&
                url.UserInfo.Length==0 && (url.Host=="haowallpaper.com" || url.Host.EndsWith(".haowallpaper.com",StringComparison.OrdinalIgnoreCase));
        }

        internal async Task<byte[]> Download(string loader,string directory,string link,CancellationToken token)
        {
            if(!configured)
            {
                CoreWebView2Environment.SetLoaderDllFolderPath(loader);
                configured=true;
            }
            token.ThrowIfCancellationRequested();
            Directory.CreateDirectory(directory);
            detail=link;
            file=Path.Combine(directory,Guid.NewGuid().ToString("N")+".tmp");
            var env=await CoreWebView2Environment.CreateAsync(null,Path.Combine(directory,"Site"));
            token.ThrowIfCancellationRequested();
            host=new Window {Title="哲风壁纸 · 登录后继续换壁纸",Width=1000,Height=720,
                MinWidth=540,MinHeight=440,WindowStartupLocation=WindowStartupLocation.CenterScreen};
            host.Closed+=(s,e)=>{closed=true;completed.TrySetCanceled();};
            using(var timeout=CancellationTokenSource.CreateLinkedTokenSource(token))
            using(timeout.Token.Register(()=>completed.TrySetCanceled()))
            {
                try
                {
                    timeout.CancelAfter(TimeSpan.FromSeconds(55));
                    handle=new WindowInteropHelper(host).EnsureHandle();
                    controller=await env.CreateCoreWebView2ControllerAsync(handle);
                    timeout.Token.ThrowIfCancellationRequested();
                    host.SizeChanged+=(s,e)=>Resize();
                    Resize();
                    controller.IsVisible=true;
                    var web=controller.CoreWebView2;
                    web.Settings.AreDefaultContextMenusEnabled=false;
                    web.Settings.AreDefaultScriptDialogsEnabled=false;
                    web.Settings.AreDevToolsEnabled=false;
                    web.Settings.IsPasswordAutosaveEnabled=false;
                    web.Settings.IsGeneralAutofillEnabled=false;
                    web.Settings.IsWebMessageEnabled=false;
                    web.PermissionRequested+=(s,e)=>e.State=CoreWebView2PermissionState.Deny;
                    web.NewWindowRequested+=(s,e)=>{
                        e.Handled=true;
                        if(requested && IsDownload(e.Uri)) web.Navigate(e.Uri);
                    };
                    web.NavigationStarting+=(s,e)=>{
                        if(e.Uri!=detail && !(requested && IsDownload(e.Uri))) e.Cancel=true;
                    };
                    web.DownloadStarting+=DownloadStarting;
                    web.ProcessFailed+=(s,e)=>completed.TrySetResult(false);
                    var loaded=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    web.NavigationCompleted+=(s,e)=>loaded.TrySetResult(e.IsSuccess);
                    web.Navigate(link);
                    if(await Task.WhenAny(loaded.Task,completed.Task)!=loaded.Task) {await completed.Task;return null;}
                    if(!await loaded.Task) return null;
                    await RequestOriginal(web,timeout);
                    bool success=await completed.Task;
                    try
                    {
                        await web.Profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.DiskCache |
                            CoreWebView2BrowsingDataKinds.DownloadHistory);
                    }
                    catch(COMException) { }
                    if(!success) return null;
                    token.ThrowIfCancellationRequested();
                    return await Task.Run(()=>WallpaperOriginals.Read(file),token);
                }
                catch(OperationCanceledException)
                {
                    if(!closed && !token.IsCancellationRequested) throw new TimeoutException();
                    throw;
                }
                finally
                {
                    try
                    {
                        if(operation!=null && operation.State==CoreWebView2DownloadState.InProgress) operation.Cancel();
                        if(controller!=null) controller.Close();
                    }
                    catch(COMException) { }
                    controller=null;
                    if(!closed) host.Close();
                    try { File.Delete(file); }
                    catch(IOException) { }
                }
            }
        }

        private void Resize()
        {
            if(controller==null || host.WindowState==WindowState.Minimized) return;
            System.Drawing.Rectangle bounds;
            if(GetClientRect(handle,out bounds) && bounds.Width>0 && bounds.Height>0) controller.Bounds=bounds;
        }

        private async Task RequestOriginal(CoreWebView2 web,CancellationTokenSource timeout)
        {
            while(!completed.Task.IsCompleted)
            {
                timeout.Token.ThrowIfCancellationRequested();
                if(web.Source!=detail) {completed.TrySetResult(false);return;}
                string state=await web.ExecuteScriptAsync(CheckPage);
                if(state=="\"guest\"" && !host.IsVisible)
                {
                    // The server-rendered page can still display the guest button while the site restores a session.
                    await Task.Delay(800,timeout.Token);
                    if(completed.Task.IsCompleted || await web.ExecuteScriptAsync(CheckPage)!=state) continue;
                    timeout.CancelAfter(TimeSpan.FromMinutes(4));
                    host.Show();
                    await web.ExecuteScriptAsync("document.querySelector('.tr-capsule__ava.is-login')?.click()");
                }
                if(state=="\"ready\"")
                {
                    timeout.CancelAfter(TimeSpan.FromSeconds(90));
                    if(completed.Task.IsCompleted || web.Source!=detail) { completed.TrySetResult(false);return; }
                    requested=true;
                    await web.ExecuteScriptAsync("document.querySelector('.DownButtom')?.click()");
                    // Keep the normal website accessible for any confirmation or account limit it displays.
                    if(host.IsVisible) host.Title="哲风壁纸 · 下载原图后自动更换";
                    for(int i=0;i<24 && operation==null && !completed.Task.IsCompleted;i++) await Task.Delay(500,timeout.Token);
                    if(operation==null && !completed.Task.IsCompleted && !host.IsVisible && web.Source==detail)
                    {
                        host.Title="哲风壁纸 · 请确认官网下载提示";
                        host.Show();
                    }
                    return;
                }
                await Task.Delay(400,timeout.Token);
            }
        }

        private void DownloadStarting(object sender,CoreWebView2DownloadStartingEventArgs e)
        {
            e.Handled=true;
            if(!requested || operation!=null || completed.Task.IsCompleted || !IsDownload(e.DownloadOperation.Uri) ||
                e.DownloadOperation.TotalBytesToReceive>WallpaperOriginals.Limit)
            {
                e.Cancel=true;
                if(operation==null) completed.TrySetResult(false);
                return;
            }
            operation=e.DownloadOperation;
            e.ResultFilePath=file;
            operation.BytesReceivedChanged+=(s,args)=>{if(operation.BytesReceived>WallpaperOriginals.Limit) operation.Cancel();};
            operation.StateChanged+=(s,args)=>CheckDownload();
            CheckDownload();
        }

        private void CheckDownload()
        {
            if(operation.State!=CoreWebView2DownloadState.InProgress)
                completed.TrySetResult(operation.State==CoreWebView2DownloadState.Completed);
        }
    }
}
