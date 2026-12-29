using System;
using System.ComponentModel;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;

namespace Qige
{
    // A second page of the existing flyout. Keeping its HWND prevents an outside-click dismissal.
    internal sealed class TopBarWifi : IDisposable
    {
        private readonly Border card;
        private readonly UIElement overview;
        private readonly FrameworkElement page;
        private readonly ItemsControl list;
        private readonly Button refresh,connect,disconnectButton,forgetButton,cancel;
        private readonly PasswordBox password;
        private readonly TextBlock feedback;
        private readonly CancellationTokenSource lifetime=new CancellationTokenSource();
        private readonly Func<CancellationToken,Task<WifiNetwork[]>> scan;
        private readonly Func<WifiNetwork,string,CancellationToken,Task<bool>> join;
        private readonly Func<WifiNetwork,CancellationToken,Task<bool>> disconnect,forget;
        private WifiNetwork selected,pendingForget;
        private bool busy;

        internal TopBarWifi(Border card,Action back,Action close,Func<CancellationToken,Task<WifiNetwork[]>> scan,
            Func<WifiNetwork,string,CancellationToken,Task<bool>> join,
            Func<WifiNetwork,CancellationToken,Task<bool>> disconnect,
            Func<WifiNetwork,CancellationToken,Task<bool>> forget)
        {
            this.card=card;
            this.scan=scan;
            this.join=join;
            this.disconnect=disconnect;
            this.forget=forget;
            overview=card.Child;
            using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("TopBarWifi.xaml"))
                page=(FrameworkElement)XamlReader.Load(stream);
            list=(ItemsControl)page.FindName("Networks");
            refresh=(Button)page.FindName("Refresh");
            connect=(Button)page.FindName("Connect");
            disconnectButton=(Button)page.FindName("Disconnect");
            forgetButton=(Button)page.FindName("Forget");
            cancel=(Button)page.FindName("Cancel");
            password=(PasswordBox)page.FindName("Password");
            feedback=(TextBlock)page.FindName("Feedback");
            var returnButton=(Button)page.FindName("Back");
            returnButton.Click+=(s,e)=>back();
            ((Button)page.FindName("Close")).Click+=(s,e)=>close();
            refresh.Click+=(s,e)=>Refresh();
            list.AddHandler(Button.ClickEvent,new RoutedEventHandler((s,e)=>{
                var row=e.OriginalSource as Button;
                if(row!=null && row.DataContext is WifiNetwork && !busy) Select((WifiNetwork)row.DataContext);
            }));
            cancel.Click+=(s,e)=>ClearSelection();
            connect.Click+=(s,e)=>Connect();
            disconnectButton.Click+=(s,e)=>{
                if(selected!=null && selected.Connected)
                    RunNetworkAction(disconnectButton,disconnect,"断开中…","断开失败");
            };
            forgetButton.Click+=(s,e)=>AskForget();
            ((Button)Part("CancelForget")).Click+=(s,e)=>CancelForget();
            ((Button)Part("ConfirmForget")).Click+=(s,e)=>FinishForget(true);
            password.PasswordChanged+=(s,e)=>{
                using(var value=password.SecurePassword)
                    Part("Placeholder").Visibility=value.Length==0 ? Visibility.Visible : Visibility.Collapsed;
            };
            password.KeyDown+=(s,e)=>{if(e.Key==Key.Enter) {e.Handled=true;Connect();}};
            card.Child=page;
            AutomationProperties.SetName(card,"可用网络");
            returnButton.Focus();
            Refresh();
        }

        private FrameworkElement Part(string name) { return (FrameworkElement)page.FindName(name); }

        private void AskForget()
        {
            if(busy || pendingForget!=null || lifetime.IsCancellationRequested ||
                selected==null || !selected.Saved || selected.Connected) return;
            pendingForget=selected;
            ((TextBlock)Part("ForgetName")).Text=selected.Name;
            AutomationProperties.SetName(Part("ConfirmForget"),"确认忘记 "+selected.Name);
            Part("WifiPage").IsEnabled=false;
            Part("ForgetDialog").Visibility=Visibility.Visible;
            FocusField((Button)Part("CancelForget"));
        }

        internal bool CancelForget()
        {
            if(pendingForget==null) return false;
            FinishForget(false);
            return true;
        }

        private void FinishForget(bool confirmed)
        {
            var target=pendingForget;
            if(target==null || lifetime.IsCancellationRequested) return;
            pendingForget=null;
            Part("ForgetDialog").Visibility=Visibility.Collapsed;
            Part("WifiPage").IsEnabled=true;
            if(!confirmed) { forgetButton.Focus();return; }
            if(target==selected && target.Saved && !target.Connected)
                RunNetworkAction(forgetButton,forget,"移除中…","无法忘记网络");
        }

        private void ClearSelection()
        {
            selected=null;
            password.Clear();
            Part("Join").Visibility=Visibility.Collapsed;
        }

        private void Select(WifiNetwork item)
        {
            if((item.Connected || item.Saved) && selected==item) { ClearSelection();return; }
            ClearSelection();
            selected=item;
            var target=(TextBlock)page.FindName("Target");
            target.Text=item.Name;
            target.ToolTip=item.Name;
            Part("Join").Visibility=Visibility.Visible;
            bool canJoin=!item.Connected && item.CanJoin;
            bool canForget=item.Saved && !item.Connected;
            cancel.Visibility=canForget ? Visibility.Collapsed : Visibility.Visible;
            forgetButton.Visibility=canForget ? Visibility.Visible : Visibility.Collapsed;
            if(canForget) AutomationProperties.SetName(forgetButton,"忘记网络 "+item.Name);
            Part("KeyField").Visibility=canJoin && item.NeedsKey ? Visibility.Visible : Visibility.Collapsed;
            connect.Visibility=canJoin ? Visibility.Visible : Visibility.Collapsed;
            disconnectButton.Visibility=item.Connected ? Visibility.Visible : Visibility.Collapsed;
            ShowError(item.Connected || canJoin ? null : "需要系统网络配置");
            if(item.Connected)
            {
                AutomationProperties.SetName(disconnectButton,"断开连接 "+item.Name);
                return;
            }
            AutomationProperties.SetName(connect,"连接到 "+item.Name);
            if(item.CanJoin && item.NeedsKey)
                password.Dispatcher.BeginInvoke(new Action(()=>{ if(password.IsVisible && !busy) FocusField(password); }));
            else if(item.CanJoin) connect.Focus();
            else cancel.Focus();
        }

        [DllImport("user32.dll")] private static extern IntPtr SetFocus(IntPtr window);

        // The desktop bar is deliberately non-activating. Only an explicit edit/selection takes focus.
        internal static void FocusField(Control field)
        {
            var source=PresentationSource.FromVisual(field) as HwndSource;
            if(source!=null) SetFocus(source.Handle);
            Keyboard.Focus(field);
        }

        private void ShowError(string text)
        {
            feedback.Text=text;
            feedback.Visibility=text==null ? Visibility.Collapsed : Visibility.Visible;
        }

        private void Notice(string text,bool loading)
        {
            ((TextBlock)Part("Message")).Text=text;
            Part("Progress").Visibility=loading ? Visibility.Visible : Visibility.Collapsed;
            Part("Notice").Visibility=text==null ? Visibility.Collapsed : Visibility.Visible;
            Part("Scroll").Visibility=text==null ? Visibility.Visible : Visibility.Collapsed;
        }

        private async void Refresh()
        {
            if(busy || lifetime.IsCancellationRequested) return;
            busy=true;
            refresh.IsEnabled=false;
            ClearSelection();
            Notice("搜索中…",true);
            var token=lifetime.Token;
            try
            {
                var networks=await scan(token);
                if(token.IsCancellationRequested) return;
                list.ItemsSource=networks;
                ((ScrollViewer)Part("Scroll")).ScrollToTop();
                Notice(networks.Length==0 ? "未找到 Wi-Fi" : null,false);
            }
            catch(Exception error)
            {
                if(!token.IsCancellationRequested) Notice(ErrorText(error,false),false);
            }
            finally { busy=false; refresh.IsEnabled=true; }
        }

        private void SetBusy(bool value)
        {
            busy=value;
            refresh.IsEnabled=list.IsEnabled=connect.IsEnabled=disconnectButton.IsEnabled=
                forgetButton.IsEnabled=cancel.IsEnabled=password.IsEnabled=!value;
        }

        private async void RunNetworkAction(Button button,Func<WifiNetwork,CancellationToken,Task<bool>> action,
            string progress,string failure)
        {
            if(busy || selected==null || !button.IsVisible || lifetime.IsCancellationRequested) return;
            var token=lifetime.Token;
            var label=button.Content;
            SetBusy(true);
            ShowError(null);
            button.Content=progress;
            try
            {
                if(!await action(selected,token))
                {
                    if(!token.IsCancellationRequested) ShowError(failure);
                    return;
                }
            }
            catch(Exception)
            {
                if(!token.IsCancellationRequested) ShowError(failure);
                return;
            }
            finally
            {
                button.Content=label;
                SetBusy(false);
            }
            if(!token.IsCancellationRequested) Refresh();
        }

        private async void Connect()
        {
            if(busy || selected==null || selected.Connected || !selected.CanJoin || lifetime.IsCancellationRequested) return;
            var token=lifetime.Token;
            SetBusy(true);
            ShowError(null);
            connect.Content="连接中…";
            try
            {
                var attempt=join(selected,password.Password,token);
                password.Clear();
                var success=await attempt;
                if(token.IsCancellationRequested) return;
                if(!success) { ShowError("连接失败");return; }
                foreach(WifiNetwork item in list.Items)
                    if(item.Adapter==selected.Adapter) item.Connected=item==selected;
                list.ItemsSource=WifiNetworks.Sort((WifiNetwork[])list.ItemsSource);
                ClearSelection();
                ((ScrollViewer)Part("Scroll")).ScrollToTop();
            }
            catch(Exception error)
            {
                if(!token.IsCancellationRequested) ShowError(ErrorText(error,true));
            }
            finally
            {
                connect.Content="连接";
                SetBusy(false);
            }
        }

        internal static string ErrorText(Exception error,bool connecting)
        {
            var native=error as Win32Exception;
            if(native!=null)
            {
                switch((uint)native.NativeErrorCode)
                {
                    case 5: return connecting ? "无网络配置权限" : "请检查定位权限";
                    case 1062: return "无线服务未启动";
                    case 0x80342002: return "Wi-Fi 已关闭";
                }
            }
            if(error is ArgumentException && connecting) return "密码格式不正确";
            if(error is InvalidOperationException && !connecting) return "未检测到无线网卡";
            return connecting ? "连接失败" : "无法获取 Wi-Fi 列表";
        }

        public void Dispose()
        {
            pendingForget=null;
            lifetime.Cancel();
            password.Clear();
            card.Child=overview;
            AutomationProperties.SetName(card,"网络");
            lifetime.Dispose();
        }
    }
}
