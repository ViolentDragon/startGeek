using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Qige;

[assembly: AssemblyProduct("启格")]

class UpdateFixture
{
    [STAThread] static int Main(string[] args)
    {
        if(args.Length>0 && args[0]==AppUpdate.InstallArgument)
            return UpgradeAssistant.RunInstall(args,message=>File.WriteAllText(
                Path.Combine(Path.GetDirectoryName(args[3]),"install-error.txt"),message));
        if(args.Length==4 && args[0]=="--update-fixture-parent")
        {
            var release=new UpdateRelease { Version=Version.Parse(args[2]), Hash=args[3] };
            using(var background=new BackgroundUpdate((item,progress,token)=>Task.FromResult(
                new AppUpdate.PreparedUpdate(args[1],AppUpdate.InstallationPath,item))))
            {
                background.SetRelease(release);
                if(!background.Prepare().GetAwaiter().GetResult()) return 1;
                background.Install();
            }
            Thread.Sleep(400);
            return 0;
        }
        if(args.Length!=3 || args[0]!=AppUpdate.CleanupArgument) return 1;
        string folder=AppDomain.CurrentDomain.BaseDirectory;
        if(File.Exists(Path.Combine(folder,"reject-"+AppUpdate.CurrentVersion))) return 9;
        AppUpdate.CleanupAfterRestart(args);
        File.WriteAllText(Path.Combine(folder,"updated.ok"),Assembly.GetExecutingAssembly().GetName().Version.ToString());
        string stage=Path.Combine(folder,args[1]);
        for(int attempt=0;attempt<200 && Directory.Exists(stage);attempt++) Thread.Sleep(50);
        return Directory.Exists(stage)?2:0;
    }
}
