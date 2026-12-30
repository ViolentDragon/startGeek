using System;
using System.IO;
using Qige;

// prepare-test.ps1 compiles both fixtures from the current source. No release cache
// or real launcher is needed, and the launch callback never starts a process.
internal static class UpgradeAssistantTests
{
    private static void Check(bool ok,string message)
    {
        if(!ok) throw new Exception(message);
        Console.WriteLine("PASS "+message);
    }

    private static void CheckInstall(string root)
    {
        string stage=Path.Combine(root,".qige-update-"+Guid.NewGuid().ToString("N"));
        string target=Path.Combine(root,"启格测试-"+Guid.NewGuid().ToString("N")+".exe");
        Directory.CreateDirectory(stage);
        try
        {
            var next=Path.Combine(root,"UpdateCandidate.exe");
            File.Copy(Path.Combine(root,"UpdateBase.exe"),target);
            File.Copy(next,Path.Combine(stage,"Qige.exe"));
            var original=UpgradeAssistant.Fingerprint(target);
            Check(UpdateEngine.Digest!=null && UpdateEngine.Replace!=null && UpdateEngine.Resume!=null,
                "standalone upgrade assistant includes the same Rust installer as the launcher");
            var release=new UpdateRelease { Version=UpgradeAssistant.Inspect(next),
                Hash=UpgradeAssistant.Fingerprint(next).Replace("-","").ToLowerInvariant() };
            Check(UpgradeAssistant.Inspect(target)==AppUpdate.CurrentVersion,"assistant recognizes a renamed current build");
            bool rejected=false;
            try { UpgradeAssistant.Install(target,"changed",stage,release,path=>{}); }
            catch(InvalidDataException) { rejected=true; }
            Check(rejected && UpgradeAssistant.Fingerprint(target)==original,"changed source cannot be overwritten");
            bool launched=false;
            try { UpgradeAssistant.Install(target,original,stage,release,path=>{launched=true;throw new IOException("test");}); }
            catch(IOException) { }
            Check(launched && UpgradeAssistant.Fingerprint(target)==original,"failed restart restores the original launcher");
            bool started=false;
            UpgradeAssistant.Install(target,original,stage,release,path=>started=path==target);
            Check(started && UpgradeAssistant.Inspect(target)==release.Version,"verified update installs at the selected path");
        }
        finally
        {
            AppUpdate.CleanStage(stage);
            File.Delete(target);
        }
        Check(!Directory.Exists(stage),"temporary installer files released");
    }

    public static int Main(string[] args)
    {
        try { CheckInstall(Path.GetFullPath(args[0]));return 0; }
        catch(Exception ex) { Console.Error.WriteLine(ex);return 1; }
    }
}
