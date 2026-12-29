using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace Qige
{
    // Keep Edge unloaded until a pet click actually selects a wallpaper.
    internal sealed class HaoDownload
    {
        private readonly string directory;
        private static Assembly sdk;
        private static string loader;

        internal HaoDownload(string dataDirectory)
        {
            directory=Path.Combine(dataDirectory,"HaoWallpaper");
        }

        private static byte[] Resource(string name)
        {
            using(var input=typeof(HaoDownload).Assembly.GetManifestResourceStream(name))
            using(var output=new MemoryStream())
            {
                if(input==null) throw new FileNotFoundException(name);
                input.CopyTo(output);
                return output.ToArray();
            }
        }

        private string LoadSdk()
        {
            if(loader!=null) return loader;
            var arch=IntPtr.Size==4 ? "x86" : (Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE")=="ARM64" ? "arm64" : "x64");
            byte[] bytes=Resource("WebView2Loader."+arch+".dll");
            string key;
            using(var hash=SHA256.Create()) key=BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-","");
            var folder=Path.Combine(directory,"WebView2",key);
            Directory.CreateDirectory(folder);
            var file=Path.Combine(folder,"WebView2Loader.dll");
            if(!File.Exists(file))
            {
                using(var output=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None)) output.Write(bytes,0,bytes.Length);
            }
            if(!File.ReadAllBytes(file).SequenceEqual(bytes)) throw new InvalidDataException("WebView2 加载器校验失败");
            sdk=Assembly.Load(Resource("Microsoft.Web.WebView2.Core.dll"));
            AppDomain.CurrentDomain.AssemblyResolve+=(sender,args)=>args.Name==sdk.FullName ? sdk : null;
            loader=folder;
            return loader;
        }

        internal Task<byte[]> Fetch(string link,CancellationToken token)
        {
            return Start(LoadSdk(),link,token);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private Task<byte[]> Start(string folder,string link,CancellationToken token)
        {
            return new HaoPage().Download(folder,directory,link,token);
        }
    }
}
