using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Qige
{
    // Search the controls of this settings window, never the user's library or text values.
    internal sealed class SettingsFinder
    {
        internal sealed class Result
        {
            internal RadioButton Tab;
            internal FrameworkElement Control;
            internal string Keywords;
            public string Title { get; internal set; }
            public string Page { get { return (string)Tab.Content; } }
            public override string ToString() { return Title+" · "+Page; }
        }

        private readonly Window window;
        private readonly TextBox query;
        private readonly ListBox matches;
        private readonly ScrollViewer navigation;
        private readonly TextBlock empty;
        private List<Result> index;
        private CatalogSearch catalog;
        private Action clearHighlight;

        internal SettingsFinder(Window window)
        {
            this.window=window;
            query=(TextBox)window.FindName("FindSetting");
            matches=(ListBox)window.FindName("SettingMatches");
            navigation=(ScrollViewer)window.FindName("SettingsNavigationScroll");
            empty=(TextBlock)window.FindName("NoSettingMatch");
            ((Grid)window.FindName("SettingSections")).AddHandler(Button.ClickEvent,new RoutedEventHandler((s,e)=>{
                var button=e.OriginalSource as Button;
                if(button!=null) Reveal((FrameworkElement)window.FindName((string)button.CommandParameter));
            }));
            query.TextChanged+=(s,e)=>Filter();
            ((Button)window.FindName("ClearSettingSearch")).Click+=(s,e)=>{query.Clear();query.Focus();};
            matches.AddHandler(Mouse.MouseUpEvent,new MouseButtonEventHandler((s,e)=>{
                if(e.ChangedButton!=MouseButton.Left) return;
                var item=ItemsControl.ContainerFromElement(matches,e.OriginalSource as DependencyObject) as ListBoxItem;
                if(item!=null && item.IsSelected) { e.Handled=true; Choose(); }
            }),true);
            window.PreviewKeyDown+=KeyDown;
            window.Closed+=(s,e)=>ClearHighlight();
        }

        private void KeyDown(object sender,KeyEventArgs e)
        {
            if(e.Key==Key.K && Keyboard.Modifiers==ModifierKeys.Control && window.FindName("Hotkey")!=e.OriginalSource)
            {
                query.Focus();
                query.SelectAll();
            }
            else if(query.Text.Length==0 || (!query.IsKeyboardFocusWithin && !matches.IsKeyboardFocusWithin)) return;
            else if(e.Key==Key.Escape)
            {
                query.Clear();
                query.Focus();
            }
            else if(e.Key==Key.Enter) Choose();
            else if((e.Key==Key.Down || e.Key==Key.Up) && matches.HasItems)
            {
                matches.SelectedIndex=Math.Max(0,Math.Min(matches.Items.Count-1,matches.SelectedIndex+(e.Key==Key.Down ? 1 : -1)));
                matches.ScrollIntoView(matches.SelectedItem);
            }
            else return;
            e.Handled=true;
        }

        private void Filter()
        {
            ClearHighlight();
            var terms=query.Text.Split((char[])null,StringSplitOptions.RemoveEmptyEntries);
            navigation.Visibility=terms.Length==0 ? Visibility.Visible : Visibility.Collapsed;
            matches.Visibility=terms.Length==0 ? Visibility.Collapsed : Visibility.Visible;
            empty.Visibility=Visibility.Collapsed;
            if(terms.Length==0) { matches.ItemsSource=null; return; }
            if(index==null)
            {
                index=BuildIndex();
                if(CatalogSearch.Native!=null) catalog=new CatalogSearch(index);
            }
            var text=query.Text.Trim();
            var ranked=catalog==null ? null : catalog.Match(index,text,terms);
            matches.ItemsSource=ranked ?? index.Where(r=>terms.All(t=>r.Keywords.IndexOf(t,StringComparison.OrdinalIgnoreCase)>=0))
                .OrderByDescending(r=>r.Title.Equals(text,StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(r=>r.Title.IndexOf(text,StringComparison.OrdinalIgnoreCase)>=0).ToList();
            if(!matches.HasItems) { empty.Visibility=Visibility.Visible;return; }
            matches.SelectedIndex=0;
            matches.ScrollIntoView(matches.SelectedItem);
        }

        private void Choose()
        {
            var result=matches.SelectedItem as Result;
            if(result==null) return;
            query.Clear();
            result.Tab.IsChecked=true;
            result.Tab.Focus();
            window.UpdateLayout();
            result.Tab.BringIntoView();
            Reveal(result.Control);
        }

        private void ClearHighlight()
        {
            if(clearHighlight!=null) clearHighlight();
            clearHighlight=null;
        }

        private void Reveal(FrameworkElement target)
        {
            ClearHighlight();
            // Navigate without invoking a command, toggling a switch or changing a draft value.
            var parent=VisualTreeHelper.GetParent(target);
            while(parent!=null && !(parent is ScrollViewer)) parent=VisualTreeHelper.GetParent(parent);
            var scroll=parent as ScrollViewer;
            if(scroll!=null)
            {
                double y=target.TranslatePoint(new Point(),scroll).Y;
                scroll.ScrollToVerticalOffset(scroll.VerticalOffset+y-Math.Max(0,(scroll.ViewportHeight-target.ActualHeight)/2));
            }
            var layer=AdornerLayer.GetAdornerLayer(target);
            if(layer==null) return;
            var ring=new Highlight(target);
            layer.Add(ring);
            var fade=new DoubleAnimation(1,0,TimeSpan.FromMilliseconds(SystemParameters.ClientAreaAnimation ? 400 : 0))
                { BeginTime=TimeSpan.FromMilliseconds(950) };
            clearHighlight=()=>{ring.BeginAnimation(UIElement.OpacityProperty,null);layer.Remove(ring);};
            var remove=clearHighlight;
            fade.Completed+=(s,e)=>{if(clearHighlight==remove) ClearHighlight();};
            ring.BeginAnimation(UIElement.OpacityProperty,fade);
        }

        private sealed class Highlight : Adorner
        {
            private readonly Pen pen;
            internal Highlight(FrameworkElement target):base(target)
            {
                IsHitTestVisible=false;
                pen=new Pen((Brush)target.FindResource("SettingsAccent"),2);
            }
            protected override void OnRender(DrawingContext dc)
            {
                var bounds=new Rect(AdornedElement.RenderSize);
                bounds.Inflate(2,2);
                dc.DrawRoundedRectangle(null,pen,bounds,8,8);
            }
        }

        private List<Result> BuildIndex()
        {
            var results=new List<Result>();
            RadioButton tab=null;
            Action<string,string,string> add=(name,title,extra)=>{
                var control=(FrameworkElement)window.FindName(name);
                var label=control as ContentControl;
                var items=control as ItemsControl;
                string choices=items==null ? "" : String.Join(" ",items.Items.OfType<string>());
                var entry=new Result { Tab=tab,Control=control,Title=title };
                entry.Keywords=String.Join(" ",entry.Page+title,AutomationProperties.GetName(control),
                    label==null ? "" : label.Content as string,choices,extra);
                results.Add(entry);
            };
            tab=(RadioButton)window.FindName("LibraryTab");
            add("TabStyle","分组标签位置","分组与显示 贴边");
            add("DefaultGroup","启动分组","分组与显示 默认");
            add("ShowSettingsButton","显示设置齿轮","F5");
            add("AddFile","添加软件","文件 拖入");
            add("ScanFolder","扫描文件夹","扫描软件 便携应用");
            add("ImportMenu","从开始菜单添加","导入");
            add("ManageGroups","管理分组","新增 删除 排序");
            add("Filter","查找收纳项","软件搜索 路径 拼音 首字母");
            add("EditEntry","编辑软件","名称 图标");
            add("MoveEntries","移动到分组","批量");
            add("RemoveEntry","移出收纳库","删除软件");
            tab=(RadioButton)window.FindName("OptionsTab");
            add("ShowTopBar","桌面顶栏","信息栏 状态栏 显示顶栏 在主屏幕显示");
            add("TopBarRunningApps","顶栏运行中的软件","信息栏 任务栏 状态栏 运行软件 运行应用 图标排序 拖动 左右 消息合并");
            add("TopBarSplitApps","顶栏分区显示","顶部栏 信息栏 Dock 固定软件 固定应用 左侧 右侧 左右分区 图标布局");
            add("TopBarPosition","顶栏停靠位置","拖动 信息栏");
            add("ReserveTopBarSpace","顶栏预留空间","信息栏 遮挡");
            add("TopBarMaterial","顶栏背景材质","信息栏");
            add("TopBarClockPosition","顶栏时间位置","时钟 信息栏");
            add("TopBarApps","顶栏应用","启动台");
            add("TopBarDate","顶栏日期与日历","日程 农历 公历 节气 节日 生日 纪念日 提醒");
            add("TopBarTime","顶栏时间","时钟 日历");
            add("TopBarInput","顶栏输入法","切换 键盘");
            add("TopBarNetwork","顶栏网络与 Wi-Fi","可用网络 网络面板 网络连接 断开 忘记 无线 宽带 IP地址 WLAN wifi");
            add("TopBarVolume","顶栏音量","声音");
            add("TopBarBattery","顶栏电池电量","电源");
            add("TopBarCpu","顶栏 CPU 占用","处理器 性能");
            add("TopBarMemory","顶栏内存占用","性能 RAM");
            add("TopBarWeather","顶栏天气","气温");
            add("TopBarCity","顶栏天气城市","Open-Meteo");
            add("TopBarNews","顶栏新闻","IT之家");
            add("HideWindowsTaskbar","隐藏 Windows 任务栏","完全隐藏任务栏 全屏 最大化");
            add("Hotkey","全局呼出快捷键","热键 面板快捷键");
            add("AutoStart","开机自启","开机启动 登录 自动启动");
            add("DefaultScope","默认检索范围","搜索 Everything");
            add("Instance","Everything 实例名","检索服务 全盘搜索");
            add("StartIndex","启动 Everything","检索服务");
            tab=(RadioButton)window.FindName("IslandTab");
            add("ShowIsland","启用灵动岛","开关");
            add("IslandAlwaysVisible","始终显示灵动岛","贴边隐藏 常驻 悬停");
            add("MessageReminders","桌面消息提醒","微信 QQ 通知 闪烁 消息通知");
            add("IslandMascotChoice","动态桌宠","宠物");
            add("ImportIslandGif","导入桌宠 GIF","动画 动图");
            add("PetClickWallpaper","桌宠随机换壁纸","桌面壁纸");
            add("PetWallpaperSource","桌宠壁纸来源","Steam 创意工坊");
            add("IslandWidgetChoice","展开内容","小组件 待办事项");
            add("IslandCity","灵动岛天气城市","天气组件");
            add("IslandMusicChoice","音乐播放器","播放 网易云音乐 Windows 音乐");
            add("AutoUsbMirror","手机投屏","安卓投屏 Android USB 无线投屏 配对 蓝牙");
            tab=(RadioButton)window.FindName("DockTab");
            add("ShowDock","显示 Dock","程序坞");
            add("ShowSystemTray","系统托盘","托盘图标");
            add("ShowQuickSettings","快捷设置","亮度 蓝牙 音量 Wi-Fi wifi 输入法");
            add("DockOpenApps","运行软件","运行中的软件 运行区 未固定 应用 浮条 叠窗 缩略图");
            add("DockSearch","固定软件","搜索 软件库 添加 排序 取消固定");
            add("DockMonitor","显示器","主屏 副屏 多屏");
            add("DockAlignment","底部对齐","位置");
            add("DockMaterial","背景材质","玻璃");
            add("DockScale","图标大小","缩放 尺寸");
            add("DockOffset","距离底边","间距 位置");
            add("DockMagnify","悬停动效","悬停动画 悬停效果 放大");
            add("DockHoverStyle","悬停样式","悬停动效 动画 预览");
            add("DockReflection","图标倒影","镜像 反射");
            add("DockReflectionOpacity","倒影强度","透明度");
            add("DockReflectionLength","倒影长度","高度");
            add("DockResetStyle","重置 Dock 外观","恢复默认");
            tab=(RadioButton)window.FindName("AppearanceTab");
            add("SettingsTheme","设置背景","主题 深色 夜间模式 跟随系统");
            add("LabelSize","软件名称字号","字体大小");
            add("LabelMode","软件名称颜色","文字颜色");
            add("PickLabelColor","自选文字颜色","软件名称 自定义颜色");
            add("ResetLabels","恢复默认字号和颜色","重置名称");
            add("WallpaperGallery","面板壁纸","背景图片 壁纸与透明度");
            add("PickBackground","本地图片","导入壁纸 自定义壁纸");
            add("BackgroundFit","图片显示方式","壁纸");
            add("BackgroundOpacity","壁纸不透明度","背景透明度");
            add("DesktopTransparency","桌面透视度","透明度");
            add("PickBackgroundColor","玻璃底色","面板配色");
            add("PickAccentColor","强调色","面板配色");
            add("DockGenie","神灯动画","Dock 窗口动画 最小化 神灯效果");
            add("DockAnimationDuration","动画时长","神灯 速度 毫秒");
            add("DockOpenAnimation","应用打开动画","还原 最大化 神灯");
            add("ResetAppearance","恢复默认外观","重置");
            tab=(RadioButton)window.FindName("CursorTab");
            add("CursorFilter","鼠标主题分类","指针 光标 新增 萌宠 简约 醒目 趣味 左手 高分屏");
            add("CursorSamples","试用光标","指针 预览");
            add("ApplyCursor","应用到系统","指针 光标");
            add("RestoreCursor","恢复原方案","指针 光标 默认");
            tab=(RadioButton)window.FindName("AboutTab");
            add("AboutVersion","当前版本","版本号");
            add("AboutUpdateSource","更新源","自动选择 镜像 Gitee GitHub 码云");
            add("AboutRefresh","刷新版本信息","最新版本");
            add("AboutUpdate","软件更新","立即更新 检查更新 下载 升级 更新日志");
            add("AboutGitHub","项目主页","GitHub");
            return results;
        }
    }
}
