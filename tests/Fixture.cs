using System;
using System.Diagnostics;
using System.IO;
using System.Management;

class Fixture
{
    static void Main(string[] args)
    {
        string folder=AppDomain.CurrentDomain.BaseDirectory;
        using (var self=Process.GetCurrentProcess())
        using (var process=new ManagementObject("Win32_Process.Handle='"+self.Id+"'"))
        {
            string[] details=new string[2+args.Length];
            details[0]=process["ParentProcessId"].ToString();
            details[1]=Environment.CurrentDirectory;
            args.CopyTo(details,2);
            File.WriteAllLines(Path.Combine(folder,"opened.info"),details);
        }
        File.WriteAllText(Path.Combine(folder,"opened.ok"),"ok");
    }
}
