using System;
using System.IO;
using System.Reflection;
using System.Threading;
using Qige;

[assembly: AssemblyProduct("启格")]
[assembly: AssemblyVersion("65000.0.0.0")]

class UpdateFixture
{
    [STAThread] static int Main(string[] args)
    {
        if(args.Length!=3 || args[0]!=AppUpdate.CleanupArgument) return 1;
        string folder=AppDomain.CurrentDomain.BaseDirectory;
        AppUpdate.CleanupAfterRestart(args);
        File.WriteAllText(Path.Combine(folder,"updated.ok"),Assembly.GetExecutingAssembly().GetName().Version.ToString());
        string stage=Path.Combine(folder,args[1]);
        for(int attempt=0;attempt<200 && Directory.Exists(stage);attempt++) Thread.Sleep(50);
        return Directory.Exists(stage)?2:0;
    }
}
