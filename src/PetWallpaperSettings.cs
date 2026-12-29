using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Qige
{
    internal sealed class PetWallpaperSettings
    {
        private readonly string folder;
        private readonly Button import;
        private readonly TextBlock feedback;
        private readonly Action refresh;

        internal PetWallpaperSettings(Window window,string dataDirectory,Action refresh,Action<string> open=null)
        {
            this.refresh=refresh;
            folder=WallpaperOriginals.Folder(dataDirectory);
            feedback=(TextBlock)window.FindName("PetPhotoFeedback");
            import=(Button)window.FindName("ImportPetPhotos");
            var screen=WallpaperOriginals.RequiredSize();
            ((TextBlock)window.FindName("WallpaperRequirement")).Text=
                "仅使用不低于 "+screen.Width+" × "+screen.Height+" 像素的哲风横屏原图。";
            if(open==null) open=target=>DesktopShell.Open(target);
            ((Button)window.FindName("VisitHao")).Click+=(s,e)=>{
                try { open(OnlineWallpaper.Home); }
                catch(Exception) { feedback.Text="无法打开浏览器，请访问 haowallpaper.com 下载原图。"; }
            };
            ((Button)window.FindName("PetPhotoFolder")).Click+=(s,e)=>{
                try { Directory.CreateDirectory(folder);open(folder); }
                catch(Exception) { feedback.Text="无法打开图库，请检查文件夹访问权限。"; }
            };
            import.Click+=async (s,e)=>{
                var dialog=new OpenFileDialog {
                    Title="选择从哲风壁纸下载的横屏原图",Multiselect=true,CheckFileExists=true,
                    Filter="壁纸原图 (*.jpg, *.jpeg, *.png, *.webp)|*.jpg;*.jpeg;*.png;*.webp"
                };
                if(dialog.ShowDialog(window)==true) await Import(dialog.FileNames);
            };
        }

        internal async Task Import(string[] paths)
        {
            import.IsEnabled=false;
            feedback.Text="正在检查 "+paths.Length+" 张图片的实际尺寸…";
            try
            {
                var screen=WallpaperOriginals.RequiredSize();
                var result=await Task.Run(()=>WallpaperOriginals.Import(folder,paths,screen));
                feedback.Text=result.ToString();
                if(result.Added>0) refresh();
            }
            catch(Exception e)
            {
                if(!WallpaperOriginals.Unreadable(e)) throw;
                feedback.Text="无法导入，请检查图片和图库的访问权限。";
            }
            finally { import.IsEnabled=true; }
        }
    }
}
