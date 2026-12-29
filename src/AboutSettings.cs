using System;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Qige
{
    internal sealed class AboutSettings
    {
        private readonly TextBlock latest,status;
        private readonly RadioButton tab;
        private readonly FrameworkElement updateDot;
        private readonly Button update,cancel;
        private readonly ProgressBar progress;
        private readonly Action restart;
        private readonly UpdateReminder reminder;
        private readonly BackgroundUpdate background;
        private CancellationTokenSource operation;
        private UpdateRelease release;
        private bool closed;

        internal bool Busy { get { return operation!=null; } }
        private UpdateState State { get { return background==null ? UpdateState.Available : background.State; } }

        internal AboutSettings(Window window,Action restart,UpdateReminder reminder=null,BackgroundUpdate background=null)
        {
            this.restart=restart;
            this.reminder=reminder;
            this.background=background;
            tab=(RadioButton)window.FindName("AboutTab");
            updateDot=(FrameworkElement)window.FindName("AboutUpdateDot");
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
            update.Click+=(sender,args)=>RunUpdate();
            cancel.Click+=(sender,args)=>{ if(operation!=null)operation.Cancel(); };
            window.Closed+=(sender,args)=>{closed=true;if(operation!=null)operation.Cancel();};
            if(reminder!=null) PresentRelease(reminder.Latest);
        }

        internal void PresentRelease(UpdateRelease detected)
        {
            if(closed || operation!=null || detected==null) return;
            SetRelease(detected);
            update.IsEnabled=State!=UpdateState.Downloading;
            progress.Visibility=State==UpdateState.Downloading ? Visibility.Visible : Visibility.Collapsed;
            if(State==UpdateState.Downloading)
            {
                ShowTransfer(background.Transfer,true);
                update.Content="下载中";
            }
            else if(State==UpdateState.Ready)
            {
                status.Text="更新包已通过校验，安装时会重启启格。";
                update.Content="立即安装";
            }
            else
            {
                ShowRelease();
                if(State==UpdateState.Failed) status.Text="后台更新失败。"+background.Error;
                update.Content=release.Version>AppUpdate.CurrentVersion ? "立即更新" : "检查更新";
            }
        }

        private void ShowTransfer(UpdateProgress transfer,bool silent)
        {
            progress.IsIndeterminate=false;
            progress.Value=transfer.Percent;
            status.Text=transfer.Label+(transfer.Percent==100 ? "\n正在校验安装包…" :
                silent ? "\n后台下载完成后会提醒你安装。" : "");
        }

        private void SetRelease(UpdateRelease detected)
        {
            bool changed=release==null || release.Version!=detected.Version;
            release=detected;
            if(!changed) return;
            bool available=release.Version>AppUpdate.CurrentVersion;
            updateDot.Visibility=available ? Visibility.Visible : Visibility.Collapsed;
            tab.ToolTip=available ? "启格 v"+release.Version+" 可更新" : null;
            AutomationProperties.SetName(tab,available ? "关于，有新版本 v"+release.Version : "关于");
            latest.Text="v"+release.Version;
        }

        private void ShowRelease()
        {
            var file=UpdateProgress.Initial(release);
            status.Text=release.Version>AppUpdate.CurrentVersion ? "发现新版本，本次下载"+file.Kind+" "+file.Size+"。" : "当前已是最新版本。";
        }

        internal void StartUpdateFromNotice()
        {
            if(reminder==null || !reminder.Arrival.HasValue || Busy) return;
            PresentRelease(reminder.Latest);
            RunUpdate();
        }

        private async void RunUpdate()
        {
            if(closed || Busy || State==UpdateState.Downloading) return;
            if(State==UpdateState.Ready)
            {
                try { background.Install(); restart(); }
                catch(Exception error) { status.Text="无法启动安装程序。"+error.GetBaseException().Message; }
                return;
            }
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
                    var detected=await (reminder==null ? AppUpdate.Check(action.Token) : reminder.CheckRelease(action.Token));
                    if(closed) return;
                    action.Token.ThrowIfCancellationRequested();
                    SetRelease(detected);
                    ShowRelease();
                }
                else
                {
                    ShowTransfer(UpdateProgress.Initial(release),false);
                    var reporting=new Progress<UpdateProgress>(value=>{
                        if(closed || operation!=action) return;
                        ShowTransfer(value,false);
                    });
                    using(var prepared=await (background==null ?
                        AppUpdate.Download(release,AppUpdate.InstallationPath,reporting,action.Token) :
                        background.Download(release,reporting,action.Token)))
                    {
                        if(closed) return;
                        action.Token.ThrowIfCancellationRequested();
                        status.Text="校验通过，正在启动内置升级助手…";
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
