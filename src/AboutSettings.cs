using System;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Qige
{
    internal sealed class AboutSettings
    {
        private readonly TextBlock latest,status,changeText;
        private readonly FrameworkElement changes;
        private readonly Expander changeLog;
        private readonly RadioButton tab;
        private readonly FrameworkElement updateDot;
        private readonly Button refresh,update,cancel;
        private readonly ComboBox source;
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
            changes=(FrameworkElement)window.FindName("AboutChanges");
            changeLog=(Expander)window.FindName("AboutChangeLog");
            changeText=(TextBlock)window.FindName("AboutChangeText");
            status=(TextBlock)window.FindName("AboutUpdateStatus");
            refresh=(Button)window.FindName("AboutRefresh");
            source=(ComboBox)window.FindName("AboutUpdateSource");
            source.SelectedIndex=reminder==null ? 0 : (int)reminder.Source;
            source.SelectionChanged+=(sender,args)=>{
                if(closed || Busy || source.SelectedIndex<0) return;
                if(reminder!=null)
                {
                    if((int)reminder.Source==source.SelectedIndex) return;
                    try { reminder.SelectSource((UpdateSource)source.SelectedIndex); }
                    catch(Exception error)
                    {
                        source.SelectedIndex=(int)reminder.Source;
                        status.Text="无法保存更新源。"+error.GetBaseException().Message;
                        return;
                    }
                }
                release=null;
                changes.Visibility=Visibility.Collapsed;
                updateDot.Visibility=Visibility.Collapsed;
                tab.ToolTip=null;
                AutomationProperties.SetName(tab,"关于");
                latest.Text="正在检查…";
                RunUpdate(false);
            };
            update=(Button)window.FindName("AboutUpdate");
            cancel=(Button)window.FindName("AboutCancelUpdate");
            progress=(ProgressBar)window.FindName("AboutUpdateProgress");
            ((Button)window.FindName("AboutGitHub")).Click+=(sender,args)=>{
                try { DesktopShell.Open(AppUpdate.ProjectUrl); }
                catch(Exception error) { status.Text="无法打开 GitHub。"+error.GetBaseException().Message; }
            };
            refresh.Click+=(sender,args)=>RunUpdate(false);
            update.Click+=(sender,args)=>RunUpdate(true);
            cancel.Click+=(sender,args)=>{ if(operation!=null)operation.Cancel(); };
            window.Closed+=(sender,args)=>{closed=true;if(operation!=null)operation.Cancel();};
            if(reminder!=null) PresentRelease(reminder.Latest);
        }

        internal void PresentRelease(UpdateRelease detected)
        {
            if(closed || operation!=null || detected==null) return;
            SetRelease(detected);
            UpdateButtons();
            progress.Visibility=State==UpdateState.Downloading ? Visibility.Visible : Visibility.Collapsed;
            if(State==UpdateState.Downloading)
            {
                ShowTransfer(background.Transfer,true);
            }
            else
            {
                ShowRelease();
                if(State==UpdateState.Failed) status.Text="后台更新失败。"+background.Error;
            }
        }

        private void UpdateButtons()
        {
            source.IsEnabled=refresh.IsEnabled=update.IsEnabled=!Busy && State!=UpdateState.Downloading;
            refresh.Opacity=refresh.IsEnabled ? 1 : .5;
            update.Content=State==UpdateState.Downloading ? "下载中" : State==UpdateState.Ready ? "立即安装" : "立即更新";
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
            latest.Text="v"+release.Version;
            if(changed) changeLog.IsExpanded=false;
            changeText.Text=release.Changes ?? "";
            changes.Visibility=changeText.Text.Length==0 ? Visibility.Collapsed : Visibility.Visible;
            if(!changed) return;
            SetIndicator(tab,updateDot,release);
        }

        internal static void SetIndicator(Window window,UpdateRelease release)
        {
            SetIndicator((RadioButton)window.FindName("AboutTab"),(FrameworkElement)window.FindName("AboutUpdateDot"),release);
        }

        private static void SetIndicator(RadioButton tab,FrameworkElement updateDot,UpdateRelease release)
        {
            bool available=release.Version>AppUpdate.CurrentVersion;
            updateDot.Visibility=available ? Visibility.Visible : Visibility.Collapsed;
            tab.ToolTip=available ? "启格 v"+release.Version+" 可更新" : null;
            AutomationProperties.SetName(tab,available ? "关于，有新版本 v"+release.Version : "关于");
        }

        private void ShowRelease()
        {
            if(State==UpdateState.Ready)
            {
                status.Text="更新包已通过校验，安装时会重启启格。";
                return;
            }
            var file=UpdateProgress.Initial(release);
            status.Text=release.Version>AppUpdate.CurrentVersion ? "发现新版本，本次下载"+file.Kind+" "+file.Size+"。" : "当前已是最新版本。";
        }

        internal void StartUpdateFromNotice()
        {
            if(reminder==null || !reminder.Arrival.HasValue || Busy) return;
            PresentRelease(reminder.Latest);
            RunUpdate(true);
        }

        private async void RunUpdate(bool install)
        {
            if(closed || Busy || State==UpdateState.Downloading) return;
            var action=new CancellationTokenSource();
            operation=action;
            bool checking=true;
            UpdateButtons();
            cancel.Visibility=Visibility.Visible;
            progress.Visibility=Visibility.Visible;
            progress.IsIndeterminate=true;
            progress.Value=0;
            try
            {
                var selected=(UpdateSource)source.SelectedIndex;
                status.Text=selected==UpdateSource.Gitee ? "正在检查 Gitee 最新版本…" : "正在检查 GitHub 最新版本…";
                var detected=await (reminder==null ? AppUpdate.Check(action.Token,AppUpdate.CurrentVersion,selected) : reminder.CheckRelease(action.Token));
                if(closed) return;
                action.Token.ThrowIfCancellationRequested();
                if(detected==null) throw new InvalidOperationException("未获取到版本信息。");
                checking=false;
                // Reuse a prepared package only if its version, size and digest still match.
                if(background!=null) background.SetRelease(detected);
                SetRelease(detected);
                ShowRelease();
                if(!install || detected.Version<=AppUpdate.CurrentVersion) return;
                if(State==UpdateState.Ready)
                {
                    background.Install();
                    restart();
                    return;
                }
                update.Content="下载中";
                ShowTransfer(UpdateProgress.Initial(detected),false);
                var reporting=new Progress<UpdateProgress>(value=>{
                    if(closed || operation!=action) return;
                    ShowTransfer(value,false);
                });
                using(var prepared=await (background==null ?
                    AppUpdate.Download(detected,AppUpdate.InstallationPath,reporting,action.Token) :
                    background.Download(detected,reporting,action.Token)))
                {
                    if(closed) return;
                    action.Token.ThrowIfCancellationRequested();
                    status.Text="校验通过，正在启动内置升级助手…";
                    cancel.Visibility=Visibility.Collapsed;
                    prepared.Start();
                    restart();
                }
            }
            catch(Exception error)
            {
                if(!closed)
                {
                    if(checking && !action.IsCancellationRequested)
                    {
                        latest.Text="获取失败";
                        changes.Visibility=Visibility.Collapsed;
                    }
                    if(action.IsCancellationRequested) status.Text=checking ? "已取消检查。" : "已取消更新。";
                    else if(error is UnauthorizedAccessException) status.Text="程序目录不可写，请以具有写入权限的方式启动启格后重试。";
                    else if(error is OperationCanceledException) status.Text="连接超时，请稍后重试。";
                    else status.Text=(checking ? "检查更新失败。" : "更新失败。")+error.GetBaseException().Message;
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
                    UpdateButtons();
                }
            }
        }
    }
}
