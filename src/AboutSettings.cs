using System;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;

namespace Qige
{
    internal sealed class AboutSettings
    {
        private readonly TextBlock latest,status;
        private readonly Button update,cancel;
        private readonly ProgressBar progress;
        private readonly Action restart;
        private CancellationTokenSource operation;
        private UpdateRelease release;
        private bool closed;

        internal AboutSettings(Window window,Action restart,UpdateRelease cached=null)
        {
            this.restart=restart;
            ((TextBlock)window.FindName("AboutVersion")).Text="v"+AppUpdate.CurrentVersion;
            latest=(TextBlock)window.FindName("AboutLatestVersion");
            status=(TextBlock)window.FindName("AboutUpdateStatus");
            update=(Button)window.FindName("AboutUpdate");
            cancel=(Button)window.FindName("AboutCancelUpdate");
            progress=(ProgressBar)window.FindName("AboutUpdateProgress");
            ((Button)window.FindName("AboutGitHub")).Click+=(sender,args)=>{
                try { DesktopShell.Open(AppUpdate.ProjectUrl); }
                catch(Exception error) { status.Text="无法打开 GitHub。"+error.GetBaseException().Message; }
            };
            update.Click+=UpdateClick;
            cancel.Click+=(sender,args)=>{ if(operation!=null)operation.Cancel(); };
            window.Closed+=(sender,args)=>{closed=true;if(operation!=null)operation.Cancel();};
            PresentRelease(cached);
        }

        internal void PresentRelease(UpdateRelease detected)
        {
            if(closed || operation!=null || detected==null) return;
            release=detected;
            ShowRelease();
            update.Content=release.Version>AppUpdate.CurrentVersion ? "立即更新" : "检查更新";
        }

        private void ShowRelease()
        {
            latest.Text="v"+release.Version;
            status.Text=release.Version>AppUpdate.CurrentVersion ? "发现新版本，点击立即更新。" : "当前已是最新版本。";
        }

        private async void UpdateClick(object sender,RoutedEventArgs args)
        {
            if(operation!=null) return;
            var action=new CancellationTokenSource();
            operation=action;
            bool downloading=release!=null && release.Version>AppUpdate.CurrentVersion;
            update.IsEnabled=false;
            cancel.Visibility=Visibility.Visible;
            progress.Visibility=Visibility.Visible;
            progress.IsIndeterminate=true;
            progress.Value=0;
            try
            {
                if(!downloading)
                {
                    status.Text="正在检查 GitHub 最新版本…";
                    release=await AppUpdate.Check(action.Token);
                    if(closed) return;
                    action.Token.ThrowIfCancellationRequested();
                    ShowRelease();
                }
                else
                {
                    status.Text="正在下载安装包…";
                    var reporting=new Progress<int>(percent=>{
                        if(closed || operation!=action) return;
                        progress.IsIndeterminate=false;
                        progress.Value=percent;
                        status.Text=percent==100 ? "下载完成，正在校验安装包…" : "正在下载 " + percent + "%";
                    });
                    using(var prepared=await AppUpdate.Download(release,Assembly.GetExecutingAssembly().Location,reporting,action.Token))
                    {
                        if(closed) return;
                        action.Token.ThrowIfCancellationRequested();
                        status.Text="校验通过，即将重启启格完成更新…";
                        cancel.Visibility=Visibility.Collapsed;
                        prepared.Start();
                        restart();
                    }
                }
            }
            catch(Exception error)
            {
                if(!closed)
                {
                    if(action.IsCancellationRequested) status.Text="已取消更新。";
                    else if(error is UnauthorizedAccessException) status.Text="程序目录不可写，请以具有写入权限的方式启动启格后重试。";
                    else if(error is OperationCanceledException) status.Text="连接超时，请稍后重试。";
                    else status.Text=(downloading ? "更新失败。" : "检查更新失败。")+error.GetBaseException().Message;
                }
            }
            finally
            {
                operation=null;
                action.Dispose();
                if(!closed)
                {
                    progress.Visibility=Visibility.Collapsed;
                    cancel.Visibility=Visibility.Collapsed;
                    update.Content=release!=null && release.Version>AppUpdate.CurrentVersion ? "立即更新" : "检查更新";
                    update.IsEnabled=true;
                }
            }
        }
    }
}
