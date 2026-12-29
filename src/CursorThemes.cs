using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Qige
{
    internal sealed class CursorSample : IDisposable
    {
        private sealed class PointerHandle : SafeHandleZeroOrMinusOneIsInvalid
        {
            internal PointerHandle(IntPtr value) : base(true) { SetHandle(value); }
            protected override bool ReleaseHandle() { return DestroyCursor(handle); }
        }

        [DllImport("user32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
        static extern IntPtr LoadImage(IntPtr instance, string file, uint type, int width, int height, uint flags);
        [DllImport("user32.dll")] static extern bool DestroyCursor(IntPtr value);

        public string Label { get; private set; }
        public ImageSource Icon { get; private set; }
        public Cursor Pointer { get; private set; }
        public string Credit { get; private set; }
        internal readonly string Id;
        internal readonly string Category;
        internal readonly bool IsNew;

        internal static SafeHandle Load(string file)
        {
            // LR_LOADFROMFILE | LR_DEFAULTSIZE. No LR_SHARED: each preview owns its handle.
            var value=LoadImage(IntPtr.Zero,file,2,0,0,0x10 | 0x40);
            if(value==IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(),Path.GetFileName(file));
            return new PointerHandle(value);
        }

        internal CursorSample(string file, string label, string id=null, string credit=null,
            string category=null, bool isNew=false)
        {
            Id=id;
            Label=label;
            Credit=credit;
            Category=category;
            IsNew=isNew;
            var handle=Load(file);
            try
            {
                Icon=Thumbnail(Imaging.CreateBitmapSourceFromHIcon(handle.DangerousGetHandle(),Int32Rect.Empty,
                    BitmapSizeOptions.FromEmptyOptions()));
                Pointer=CursorInteropHelper.Create(handle);
            }
            catch { handle.Dispose(); throw; }
        }

        // A cursor's hotspot sits in a transparent canvas. Center only the gallery image.
        private static BitmapSource Thumbnail(BitmapSource bitmap)
        {
            int w=bitmap.PixelWidth,h=bitmap.PixelHeight;
            var pixels=new byte[w*h*4];
            new FormatConvertedBitmap(bitmap,PixelFormats.Bgra32,null,0).CopyPixels(pixels,w*4,0);
            int left=w,top=h,right=-1,bottom=-1;
            for(int y=0;y<h;y++)
                for(int x=0;x<w;x++)
                    if(pixels[4*(y*w+x)+3]>8)
                    {
                        left=Math.Min(left,x); right=Math.Max(right,x);
                        top=Math.Min(top,y); bottom=Math.Max(bottom,y);
                    }
            if(right>=left) bitmap=new CroppedBitmap(bitmap,new Int32Rect(left,top,right-left+1,bottom-top+1));
            bitmap.Freeze();
            return bitmap;
        }

        public void Dispose() { Pointer.Dispose(); }
    }

    // Only the gallery arrows and the selected samples are needed while browsing.
    internal sealed class CursorThemes : IDisposable
    {
        internal static readonly string[] Roles = {
            "Arrow","Help","AppStarting","Wait","Crosshair","IBeam","NWPen","No",
            "SizeNS","SizeWE","SizeNWSE","SizeNESW","SizeAll","UpArrow","Hand","Pin","Person"
        };
        private readonly ZipArchive archive;
        private readonly string folder;
        internal readonly List<CursorSample> Gallery=new List<CursorSample>();

        internal CursorThemes(string folder)
        {
            this.folder=folder;
            archive=new ZipArchive(Assembly.GetExecutingAssembly().GetManifestResourceStream("CursorThemes.zip"),ZipArchiveMode.Read);
            try
            {
                using(var reader=new StreamReader(archive.GetEntry("catalog.tsv").Open()))
                {
                    string line;
                    while((line=reader.ReadLine())!=null)
                    {
                        var fields=line.Split('\t');
                        string site=fields[3].StartsWith("https://www.rw-designer.com/") ? "RealWorld" :
                            fields[3].StartsWith("https://kenney.nl/") ? "Kenney.nl" :
                            fields[3].StartsWith("https://gitlab.com/") ? "GitLab" : "GitHub";
                        Gallery.Add(new CursorSample(Extract(fields[0],"Arrow"),fields[1],fields[0],
                            fields[2]+"  ·  "+site,fields[4],fields.Length>5 && fields[5]=="new"));
                    }
                }
            }
            catch { Dispose(); throw; }
        }

        private string Extract(string id, string role)
        {
            string key=id+"/"+role;
            var item=archive.GetEntry(key+".cur") ?? archive.GetEntry(key+".ani");
            if(item==null) return null;
            string directory=Path.Combine(folder,id);
            string path=Path.Combine(directory,item.Name);
            using(var bytes=new MemoryStream())
            {
                using(var stream=item.Open()) stream.CopyTo(bytes);
                byte[] packed=bytes.ToArray();
                if(File.Exists(path) && new FileInfo(path).Length==packed.Length &&
                    File.ReadAllBytes(path).SequenceEqual(packed)) return path;
                Directory.CreateDirectory(directory);
                string staged=path+".tmp";
                File.WriteAllBytes(staged,packed);
                if(File.Exists(path)) File.Replace(staged,path,null);
                else File.Move(staged,path);
            }
            return path;
        }

        internal CursorSample Sample(string id,string role,string label)
        {
            return new CursorSample(Extract(id,role),label);
        }

        internal Dictionary<string,string> Prepare(string id)
        {
            var files=new Dictionary<string,string>();
            foreach(string role in Roles)
            {
                string path=Extract(id,role);
                if(path==null && (role=="Pin" || role=="Person")) continue;
                if(path==null) throw new InvalidDataException("缺少光标文件 "+role);
                // Check every native handle before changing any of the user's system cursors.
                using(CursorSample.Load(path)) files.Add(role,path);
            }
            return files;
        }

        public void Dispose()
        {
            foreach(var item in Gallery) item.Dispose();
            archive.Dispose();
        }
    }

    internal sealed class CursorSchemes
    {
        private const string Settings=@"Control Panel\Cursors";
        private const string Backup=@"Software\QigeLauncher\OriginalCursors";
        private const string Source="Scheme Source";
        private static readonly string[] Names=CursorThemes.Roles.Concat(new[]{"",Source}).ToArray();
        private readonly RegistryKey user;
        private readonly Func<bool> reload;
        internal readonly string Folder;

        [DllImport("user32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
        static extern bool SystemParametersInfo(uint action,uint param,IntPtr data,uint flags);

        internal CursorSchemes() : this(Registry.CurrentUser,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"QigeLauncher","Cursors"),
            () => SystemParametersInfo(0x0057,0,IntPtr.Zero,0)) {} // SPI_SETCURSORS

        internal CursorSchemes(RegistryKey user,string folder,Func<bool> reload)
        {
            this.user=user;
            Folder=folder;
            this.reload=reload;
        }

        // Preserve missing values, the unnamed scheme, and unexpanded %SystemRoot% paths.
        private sealed class Scheme
        {
            private readonly Dictionary<string,object> values=new Dictionary<string,object>();
            private readonly Dictionary<string,RegistryValueKind> kinds=new Dictionary<string,RegistryValueKind>();

            internal Scheme(RegistryKey key)
            {
                if(key==null) return;
                foreach(string name in Names)
                {
                    var value=key.GetValue(name,null,RegistryValueOptions.DoNotExpandEnvironmentNames);
                    if(value!=null) Set(name,value,key.GetValueKind(name));
                }
            }
            internal void Set(string name,object value,RegistryValueKind kind)
            {
                values[name]=value;
                kinds[name]=kind;
            }
            internal void Write(RegistryKey key)
            {
                foreach(string name in Names)
                    if(values.ContainsKey(name)) key.SetValue(name,values[name],kinds[name]);
                    else key.DeleteValue(name,false);
            }
        }

        internal string ActiveId()
        {
            using(var current=user.OpenSubKey(Settings))
            {
                var arrow=current==null ? null : current.GetValue("Arrow") as string;
                if(String.IsNullOrEmpty(arrow) || !arrow.StartsWith(Folder+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
                    return null;
                return Path.GetFileName(Path.GetDirectoryName(arrow));
            }
        }

        internal bool CanRestore()
        {
            using(var original=user.OpenSubKey(Backup))
                return original!=null && Equals(original.GetValue("Ready"),1) && ActiveId()!=null;
        }

        internal void Apply(string label,Dictionary<string,string> files)
        {
            bool managed=ActiveId()!=null;
            using(var current=user.CreateSubKey(Settings))
            {
                var before=new Scheme(current);
                if(!managed)
                {
                    using(var saved=user.CreateSubKey(Backup))
                    {
                        saved.DeleteValue("Ready",false);
                        before.Write(saved);
                        saved.SetValue("Ready",1);
                    }
                }
                // Start with the original so a 15-role pack never inherits Pin/Person from another pack.
                var next=Original();
                foreach(var pair in files) next.Set(pair.Key,pair.Value,RegistryValueKind.String);
                next.Set("","启格 · "+label,RegistryValueKind.String);
                next.Set(Source,1,RegistryValueKind.DWord);
                Commit(current,before,next);
            }
        }

        private Scheme Original()
        {
            using(var saved=user.OpenSubKey(Backup))
            {
                if(saved==null || !Equals(saved.GetValue("Ready"),1))
                    throw new InvalidOperationException("找不到原方案备份，请在 Windows 中重新选择指针方案。");
                return new Scheme(saved);
            }
        }

        internal void Restore()
        {
            if(!CanRestore()) throw new InvalidOperationException("系统指针方案已改变，请重新打开鼠标美化。");
            using(var current=user.CreateSubKey(Settings))
                Commit(current,new Scheme(current),Original());
        }

        private void Commit(RegistryKey current,Scheme before,Scheme next)
        {
            try
            {
                next.Write(current);
                if(!reload()) throw new InvalidOperationException("Windows 未能刷新指针。");
            }
            catch
            {
                before.Write(current);
                if(!reload()) throw new InvalidOperationException("已回退指针配置，请重新登录以刷新光标。");
                throw;
            }
        }
    }
}
