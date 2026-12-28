using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Qige
{
    internal enum TrayExitResult { Exited, StillRunning, Unavailable }

    internal static partial class DockWindows
    {
        [DllImport("kernel32.dll")] private static extern bool IsProcessCritical(SafeProcessHandle handle,out bool critical);
        [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(SafeProcessHandle handle,uint timeout);
        [DllImport("kernel32.dll")] private static extern bool TerminateProcess(SafeProcessHandle handle,uint code);

        // Never select a process by its tooltip or executable name. Keep only its identity in the snapshot.
        internal static Func<bool,TrayExitResult> TrayExit(uint pid,DateTime started,string image,Func<bool> registered=null)
        {
            if(pid==0 || pid==CurrentPid || String.IsNullOrEmpty(image) || started==default(DateTime) ||
                image.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows)+@"\",StringComparison.OrdinalIgnoreCase) ||
                String.Equals(Path.GetFileName(image),"explorer.exe",StringComparison.OrdinalIgnoreCase)) return null;
            return force=>{
                const uint query=0x1000, synchronize=0x100000, terminate=1;
                // Revalidate the same handle used for the action, including after the confirmation dialog.
                using(var process=OpenProcess(query|synchronize|(force ? terminate : 0u),false,pid))
                {
                    long created,exit,kernel,user;
                    uint session,ownSession;
                    bool critical;
                    if(process.IsInvalid || !GetProcessTimes(process,out created,out exit,out kernel,out user) ||
                        created!=started.ToFileTimeUtc() || !ProcessIdToSessionId(pid,out session) ||
                        !ProcessIdToSessionId(CurrentPid,out ownSession) || session!=ownSession ||
                        !String.Equals(image,ProcessImage(pid),StringComparison.OrdinalIgnoreCase) ||
                        !IsProcessCritical(process,out critical) || critical ||
                        (registered!=null && !registered())) return TrayExitResult.Unavailable;
                    if(force)
                    {
                        if(!TerminateProcess(process,1)) return TrayExitResult.Unavailable;
                    }
                    else if(!RequestTrayClose(pid)) return TrayExitResult.StillRunning;
                    switch(WaitForSingleObject(process,2000))
                    {
                        case 0: return TrayExitResult.Exited;
                        case 258: return TrayExitResult.StillRunning;
                        default: return TrayExitResult.Unavailable;
                    }
                }
            };
        }

        private static bool RequestTrayClose(uint pid)
        {
            var frames=new List<IntPtr>();
            var hidden=IntPtr.Zero;
            long largest=0;
            EnumWindows((window,state)=>{
                uint owner;
                GetWindowThreadProcessId(window,out owner);
                if(owner!=pid || GetWindowTextLength(window)==0 || !IsApplicationFrame(window)) return true;
                if(IsWindowVisible(window)) frames.Add(window);
                else
                {
                    // A tray-only app may have a hidden main frame. Skip small helper and callback windows.
                    System.Drawing.Rectangle bounds;
                    if(!GetWindowRect(window,out bounds)) return true;
                    int width=bounds.Width-bounds.X,height=bounds.Height-bounds.Y;
                    // A minimized window can retain its tiny iconic bounds after being hidden.
                    if(!IsIconic(window) && (width<160 || height<100)) return true;
                    long area=Math.Max(1,(long)width*height);
                    if(area>largest) { hidden=window;largest=area; }
                }
                return true;
            },IntPtr.Zero);
            if(frames.Count==0 && hidden!=IntPtr.Zero) frames.Add(hidden);
            bool sent=false;
            foreach(var window in frames)
            {
                uint owner;
                GetWindowThreadProcessId(window,out owner);
                if(owner!=pid || IslandNoticeActions.InputWindow(new IslandNotice {
                    TargetProcess=pid,TargetWindow=window })!=window) continue;
                sent|=PostMessage(window,0x0010,IntPtr.Zero,IntPtr.Zero); // WM_CLOSE allows save prompts.
            }
            return sent;
        }
    }
}
