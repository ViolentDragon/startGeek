using System;
using System.Drawing;
using System.IO;
using System.Security.Cryptography;
using System.Windows.Media.Imaging;
using Forms=System.Windows.Forms;

namespace Qige
{
    internal static class WallpaperOriginals
    {
        internal const int Limit=64*1024*1024;

        // Screen.Bounds is in physical pixels in this DPI-aware process.
        internal static Size RequiredSize()
        {
            var bounds=Forms.Screen.PrimaryScreen.Bounds;
            int width=bounds.Width,height=bounds.Height;
            foreach(var screen in Forms.Screen.AllScreens)
            {
                var other=screen.Bounds;
                if(other.Width<other.Height) continue;
                width=Math.Max(width,other.Width);
                height=Math.Max(height,other.Height);
            }
            return new Size(width,height);
        }

        internal static string Folder(string dataDirectory)
        {
            return Path.Combine(dataDirectory,"PetWallpapers","Originals");
        }

        internal static bool Picture(string file)
        {
            switch(Path.GetExtension(file).ToLowerInvariant())
            {
                case ".jpg": case ".jpeg": case ".png": case ".webp": return true;
                default: return false;
            }
        }

        internal static byte[] Read(string file)
        {
            using(var input=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                if(input.Length<12 || input.Length>Limit) throw new InvalidDataException();
                using(var reader=new BinaryReader(input)) return reader.ReadBytes((int)input.Length);
            }
        }

        internal static string Extension(byte[] bytes)
        {
            if(bytes.Length>=12 && bytes.Length<=Limit)
            {
                if(bytes[0]==0xff && bytes[1]==0xd8 && bytes[2]==0xff) return ".jpg";
                if(BitConverter.ToUInt64(bytes,0)==0x0a1a0a0d474e5089UL) return ".png";
                if(BitConverter.ToUInt32(bytes,0)==0x46464952 && BitConverter.ToUInt32(bytes,8)==0x50424557) return ".webp";
            }
            throw new InvalidDataException("仅支持静态 JPG、PNG 和 WebP 图片");
        }

        // Never infer resolution from a filename, catalog dimensions, or WPF layout units.
        internal static bool Fits(byte[] bytes,Size screen,Size advertised=new Size())
        {
            string format=Extension(bytes);
            // On-demand decoders can report full dimensions even for incomplete downloads.
            int end=bytes.Length;
            if((format==".jpg" && (bytes[end-2]!=0xff || bytes[end-1]!=0xd9)) ||
                (format==".png" && BitConverter.ToUInt64(bytes,end-8)!=0x826042ae444e4549UL) ||
                (format==".webp" && (BitConverter.ToUInt32(bytes,4)!=end-8 ||
                    (end>20 && BitConverter.ToUInt32(bytes,12)==0x58385056 && (bytes[20]&2)!=0))))
                throw new InvalidDataException("图片不完整或含有动画");
            using(var stream=new MemoryStream(bytes,false))
            {
                var decoder=BitmapDecoder.Create(stream,BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.OnDemand);
                var frame=decoder.Frames[0];
                int w=frame.PixelWidth,h=frame.PixelHeight;
                if(decoder.Frames.Count!=1 || w>8192 || h>8192 || (long)w*h>36000000)
                    throw new InvalidDataException("图片超出静态壁纸规格");
                return w>h && w>=screen.Width && h>=screen.Height &&
                    (advertised.Width==0 || w==advertised.Width) && (advertised.Height==0 || h==advertised.Height);
            }
        }

        // Windows cannot always set WebP directly. Convert only that format, without resampling.
        internal static byte[] WebPToPng(byte[] data)
        {
            using(var input=new MemoryStream(data,false))
            using(var output=new MemoryStream())
            {
                var frame=BitmapDecoder.Create(input,BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.OnDemand).Frames[0];
                var encoder=new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(frame));
                encoder.Save(output);
                return output.ToArray();
            }
        }

        internal sealed class ImportResult
        {
            internal int Added,Duplicate,TooSmall,Invalid;
            public override string ToString()
            {
                return "已导入 "+Added+" 张"+(Duplicate>0 ? "，重复 "+Duplicate+" 张" : "")+
                    (TooSmall>0 ? "，尺寸不符 "+TooSmall+" 张" : "")+(Invalid>0 ? "，无法读取 "+Invalid+" 张" : "");
            }
        }

        internal static ImportResult Import(string folder,string[] paths,Size screen)
        {
            Directory.CreateDirectory(folder);
            var result=new ImportResult();
            using(var hash=SHA256.Create())
            foreach(string path in paths)
            {
                try
                {
                    byte[] bytes=Read(path);
                    if(!Fits(bytes,screen)) {result.TooSmall++;continue;}
                    string key=BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-","");
                    string dest=Path.Combine(folder,key+Extension(bytes));
                    if(File.Exists(dest)) {result.Duplicate++;continue;}
                    string temp=Path.Combine(folder,Guid.NewGuid().ToString("N")+".tmp");
                    try
                    {
                        File.WriteAllBytes(temp,bytes);
                        File.Move(temp,dest);
                        result.Added++;
                    }
                    finally { if(File.Exists(temp)) File.Delete(temp); }
                }
                catch(Exception e)
                {
                    if(!Unreadable(e)) throw;
                    result.Invalid++;
                }
            }
            return result;
        }

        internal static bool Unreadable(Exception error)
        {
            return error is IOException || error is InvalidDataException || error is FileFormatException ||
                error is NotSupportedException || error is UnauthorizedAccessException || error is ArgumentException ||
                error is System.Runtime.InteropServices.COMException;
        }
    }
}
