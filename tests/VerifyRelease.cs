using System;
using System.IO;
using System.Net;
using System.Threading;
using Qige;

// Exercise the same discovery, transfer, product, version and hash checks as the launcher.
internal static class VerifyRelease
{
    static int Main(string[] args)
    {
        try
        {
            ServicePointManager.SecurityProtocol=SecurityProtocolType.Tls12;
            var site=(UpdateSource)Enum.Parse(typeof(UpdateSource),args[0]);
            var previous=new Version(args[1].Substring(1));
            var tag=args[2];
            using(var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(6)))
            {
                var release=AppUpdate.Check(timeout.Token,previous,site).GetAwaiter().GetResult();
                var host=site==UpdateSource.GitHub ? AppUpdate.ProjectUrl : AppUpdate.GiteeUrl;
                if("v"+release.Version!=tag || release.Download.AbsoluteUri!=host+"/releases/download/"+tag+"/Qige.exe" ||
                    !String.Equals(release.Hash,args[3],StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Unexpected update or fallback source: "+release.Download);

                // Always prove the full public package works even if a patch or mirror is available.
                release.Delta=null;
                release.Fallbacks=new Uri[0];
                string package=Path.Combine(Path.GetTempPath(),"qige-verify-"+Guid.NewGuid().ToString("N")+".exe");
                try
                {
                    AppUpdate.DownloadPackage(release,null,package,null,timeout.Token).GetAwaiter().GetResult();
                    Console.WriteLine("Verified public {0} update from {1} to {2}",site,args[1],tag);
                }
                finally { File.Delete(package); }
            }
            return 0;
        }
        catch(Exception error)
        {
            Console.Error.WriteLine(error.GetBaseException().Message);
            return 1;
        }
    }
}
