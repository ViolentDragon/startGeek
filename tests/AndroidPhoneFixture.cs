using System;
using System.IO;
using System.Linq;
using System.Threading;

class AndroidPhoneFixture
{
    const string address = "192.0.2.1:37999";
    const string pairing = "192.0.2.1:38999";
    const string pan = "192.0.2.5";

    // The children replace only adb and scrcpy in the isolated test package.
    static int Main(string[] args)
    {
        string exe = Path.GetFileNameWithoutExtension(Environment.GetCommandLineArgs()[0]);
        string log = Path.Combine(Environment.CurrentDirectory, "calls");
        // The parent polls the log and several mock devices may start together.
        // Retry the open only, so a record can never be appended twice.
        FileStream output;
        for(int attempt=0;;attempt++)
        {
            try { output=new FileStream(log,FileMode.Append,FileAccess.Write,FileShare.Read);break; }
            catch(IOException error)
            {
                if((error.HResult&0xffff)!=32 || attempt>=50) throw;
                Thread.Sleep(10);
            }
        }
        using(var writer=new StreamWriter(output))
            writer.WriteLine(exe + " " + string.Join(" ", args));
        if (exe == "scrcpy") { for (int n = 0; n < 400 && File.Exists("hold"); n++) Thread.Sleep(50); return 0; }
        if (args.SequenceEqual(new[] { "devices" })) { Console.WriteLine("List of devices attached"); if (File.Exists("devices")) Console.Write(File.ReadAllText("devices")); return 0; }
        if (args.SequenceEqual(new[] { "mdns", "services" })) { Console.WriteLine("List of discovered mdns services"); if (File.Exists("mdns")) Console.Write(File.ReadAllText("mdns")); return 0; }
        if (args[0] == "pair")
        {
            bool ok = args.Length == 2 && (args[1] == pairing || args[1] == pan + ":38999") && Console.ReadLine() == "012345";
            Console.WriteLine(ok ? "Successfully paired to " + args[1] : "Failed");
            return ok ? 0 : 1;
        }
        if (args[0] == "connect") { Console.WriteLine(File.Exists("refuse") ? "cannot connect" : "already connected to " + args[1]); return 0; }
        if (args[0] == "-s") { Console.WriteLine(File.Exists("offline") ? "offline" : "device"); return 0; }
        if (args.SequenceEqual(new[]{"-d","wait-for-device"}))
        {
            while (!File.Exists("usb-state") || File.ReadAllText("usb-state").Trim() != "device") Thread.Sleep(50);
            return 0;
        }
        if (args.SequenceEqual(new[]{"-d","get-state"}))
        {
            var state = File.Exists("usb-state") ? File.ReadAllText("usb-state") : "device";
            if (state == "device") { Console.WriteLine(state); return 0; }
            Console.Error.WriteLine("error: " + state); return 1;
        }
        return args[0] == "disconnect" && args.Length == 2 && (args[1] == address || args[1] == pan + ":37999") ? 0 : 1;
    }
}
