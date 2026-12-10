using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace Qige
{
    internal sealed class IslandMusicCard : IDisposable
    {
        private readonly Border card;
        private readonly Button toggle,previous,play,next,showPlayer;
        private readonly TextBlock title,artist,feedback;
        private readonly DockPanel help;
        private readonly ImageBrush art;
        private readonly Func<Task<string>> launch;
        private readonly Func<string,Task<IslandTrack>> read;
        private readonly DispatcherTimer poll=new DispatcherTimer { Interval=TimeSpan.FromSeconds(1) };
        private string target,launchError,controlError;
        private IslandTrack track;
        private bool launched,launching,reading,sending,disposed;
        private int generation,playerVersion;

        public IslandMusicCard(Window window,Func<Task<string>> launch,Func<string,Task<IslandTrack>> read)
        {
            this.launch=launch; this.read=read;
            card=(Border)window.FindName("MusicCard"); toggle=(Button)window.FindName("IslandMusic");
            title=(TextBlock)window.FindName("TrackTitle"); artist=(TextBlock)window.FindName("TrackArtist");
            feedback=(TextBlock)window.FindName("MusicFeedback"); help=(DockPanel)window.FindName("PlayerHelp");
            art=(ImageBrush)window.FindName("AlbumArt");
            previous=(Button)window.FindName("PreviousTrack"); play=(Button)window.FindName("PlayPause"); next=(Button)window.FindName("NextTrack");
            showPlayer=(Button)window.FindName("ShowPlayer");
            toggle.Click+=async (s,e)=>{
                bool open=card.Visibility!=Visibility.Visible;
                card.Visibility=open ? Visibility.Visible : Visibility.Collapsed;
                LabelToggle();
                if (open && !launched) await Launch();
            };
            showPlayer.Click+=async (s,e)=>await Launch();
            previous.Click+=async (s,e)=>await Send(track==null ? null : track.Previous);
            play.Click+=async (s,e)=>await Send(track==null ? null : track.PlayPause);
            next.Click+=async (s,e)=>await Send(track==null ? null : track.Next);
            poll.Tick+=async (s,e)=>await Refresh();
            card.IsVisibleChanged+=async (s,e)=>{
                generation++;
                if (!card.IsVisible || disposed) { poll.Stop(); return; }
                track=null; controlError=null; Render();
                poll.Start(); await Refresh();
            };
        }

        internal void Apply(string value)
        {
            value=value ?? "";
            if (target!=value)
            {
                target=value; playerVersion++; generation++;
                launching=false; launched=false; sending=false; launchError=null; controlError=null; track=null;
                card.Visibility=Visibility.Collapsed;
            }
            LabelToggle();
        }

        private void LabelToggle()
        {
            bool open=card.Visibility==Visibility.Visible;
            string label=open ? "收起音乐卡片" : launched ? "展开音乐卡片" :
                String.IsNullOrEmpty(target) ? "打开网易云音乐" : "打开音乐播放器";
            toggle.ToolTip=label;
            AutomationProperties.SetName(toggle,label);
            toggle.Background=open ? (Brush)toggle.FindResource("MusicSelected") : Brushes.Transparent;
        }

        private async Task Launch()
        {
            if (launching || disposed) return;
            int version=playerVersion;
            launching=true; launchError=null; Render();
            try { string error=await launch(); if(version==playerVersion) launchError=error; }
            catch(Exception) { if(version==playerVersion) launchError="播放器未能启动，请重试。"; }
            finally
            {
                if(!disposed && version==playerVersion)
                {
                    launching=false; launched=String.IsNullOrEmpty(launchError); LabelToggle(); Render();
                }
            }
        }

        private async Task Refresh()
        {
            if (reading || disposed || !card.IsVisible) return;
            int version=generation;
            reading=true;
            try
            {
                var result=await read(target);
                if(version==generation && !disposed) { track=result; Render(); }
            }
            catch(Exception)
            {
                if(version==generation && !disposed) { track=null; Render("暂时无法读取 Windows 媒体控件。"); }
            }
            finally { reading=false; }
        }

        private async Task Send(Func<Task<bool>> command)
        {
            if (sending || command==null) return;
            int version=playerVersion;
            sending=true; controlError=null; Render();
            bool success=false;
            try { success=await command(); }
            catch(Exception) { }
            if (disposed || version!=playerVersion) return;
            sending=false; controlError=success ? null : "播放器未接受操作，请重试。";
            Render(); await Refresh();
        }

        private void Render(string unavailable=null)
        {
            bool playing=track!=null && track.Playing;
            string player=String.IsNullOrEmpty(target) ? "网易云音乐" : "音乐播放器";
            title.Text=track!=null && !String.IsNullOrWhiteSpace(track.Title) ? track.Title : player;
            artist.Text=track!=null && !String.IsNullOrWhiteSpace(track.Artist) ? track.Artist :
                track!=null ? (playing ? "正在播放" : "已连接播放器") : launching ? "正在打开…" : "等待播放";
            title.ToolTip=title.Text; artist.ToolTip=artist.Text; art.ImageSource=track==null ? null : track.Cover;
            play.Content=playing ? "\uE769" : "\uE768";
            play.ToolTip=playing ? "暂停" : "播放"; AutomationProperties.SetName(play,(string)play.ToolTip);
            previous.IsEnabled=!sending && track!=null && track.Previous!=null;
            play.IsEnabled=!sending && track!=null && track.PlayPause!=null;
            next.IsEnabled=!sending && track!=null && track.Next!=null;
            string message=controlError ?? (track!=null ? null : launchError ?? unavailable ??
                (launching ? null : "请在播放器中播放歌曲，并开启系统媒体控件。"));
            help.Visibility=String.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
            feedback.Text=message; showPlayer.IsEnabled=!launching;
        }

        public void Dispose() { disposed=true; generation++; playerVersion++; poll.Stop(); }
    }
}
