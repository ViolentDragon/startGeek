using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Qige
{
    // The Windows 11 icon cache includes old installations. A matching executable
    // alone is insufficient: require a live shell registration for this icon.
    internal static partial class DockWindows
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct TrayId
        {
            internal uint Size;
            internal IntPtr Window;
            internal uint Id;
            internal Guid Guid;
        }

        [DllImport("shell32.dll")]
        private static extern int Shell_NotifyIconGetRect(ref TrayId icon,out System.Drawing.Rectangle bounds);
        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr window,out System.Drawing.Rectangle bounds);

        private static bool Registered(TrayId icon)
        {
            System.Drawing.Rectangle rect;
            return Shell_NotifyIconGetRect(ref icon,out rect)>=0;
        }

        // Explorer often caches just 16 or 20 pixels. Use the verified running
        // process path, never the potentially stale path stored in the cache.
        internal static BitmapSource TrayIcon(uint pid,BitmapSource snapshot)
        {
            if(snapshot!=null && Math.Min(snapshot.PixelWidth,snapshot.PixelHeight)>=48) return snapshot;
            try
            {
                var file=ProcessImage(pid);
                return file==null ? snapshot : Discovery.ExecutableIcon(file) ?? snapshot;
            }
            catch(Win32Exception) { }
            catch(ArgumentException) { }
            catch(InvalidOperationException) { }
            catch(IOException) { }
            catch(UnauthorizedAccessException) { }
            catch(NotSupportedException) { }
            return snapshot;
        }

        private static Dictionary<uint,List<IntPtr>> TrayWindows()
        {
            var windows=new Dictionary<uint,List<IntPtr>>();
            Action<IntPtr> add=handle=>{
                uint pid;
                GetWindowThreadProcessId(handle,out pid);
                List<IntPtr> list;
                if(!windows.TryGetValue(pid,out list)) windows[pid]=list=new List<IntPtr>();
                list.Add(handle);
            };
            EnumWindows((window,state)=>{add(window);return true;},IntPtr.Zero);
            IntPtr next=IntPtr.Zero;
            while((next=FindWindowEx(new IntPtr(-3),next,null,null))!=IntPtr.Zero) add(next);
            return windows;
        }

        internal static List<SystemTray.Item> RegisteredIcons()
        {
            var result=new List<SystemTray.Item>();
            VisitRegisteredIcons((key,id,owner,name,unique)=>{
                string tip=(key.GetValue("InitialTooltip") as string ?? "").Trim();
                var bytes=key.GetValue("IconSnapshot") as byte[];
                DateTime started;
                using(var process=Process.GetProcessById((int)owner)) started=process.StartTime;
                var image=ProcessImage(owner);
                result.Add(new SystemTray.Item {
                    Name=tip.Length>0 ? tip : name, ProcessName=name, IsLauncher=owner==CurrentPid,
                    Owner=owner, Path=image,
                    Exit=unique ? TrayExit(owner,started,image,()=>Registered(id)) : null,
                    Icon=TrayIcon(owner,bytes!=null && bytes.Length<=1048576 ? CustomIcons.ReadBytes(bytes) : null),
                    Activate=()=>Registered(id) && ActivateTrayOwner(owner,started,name)
                });
            });
            return result;
        }

        // Top bar polling needs live owners only. Leave icon decoding and
        // Explorer automation to the tray popup.
        private static void VisitRegisteredIcons(Action<RegistryKey,TrayId,uint,string,bool> visit)
        {
            using(var cache=Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings"))
            {
                if(cache==null) return;
                var windows=TrayWindows();
                var processes=new Dictionary<string,List<uint>>(StringComparer.OrdinalIgnoreCase);
                foreach(var pid in windows.Keys)
                {
                    try
                    {
                        using(var process=Process.GetProcessById((int)pid))
                        {
                            List<uint> ids;
                            string name=process.ProcessName;
                            if(!processes.TryGetValue(name,out ids)) processes[name]=ids=new List<uint>();
                            ids.Add(pid);
                        }
                    }
                    catch(Win32Exception) { }
                    catch(InvalidOperationException) { }
                    catch(ArgumentException) { }
                }

                var known=new HashSet<string>();
                foreach(var keyName in cache.GetSubKeyNames())
                {
                    try
                    {
                        using(var key=cache.OpenSubKey(keyName))
                        {
                            if(key==null) continue;
                            string path=key.GetValue("ExecutablePath") as string;
                            string name=Path.GetFileNameWithoutExtension(path);
                            List<uint> owners;
                            if(String.IsNullOrEmpty(name) || !processes.TryGetValue(name,out owners)) continue;
                            var id=new TrayId {Size=(uint)Marshal.SizeOf(typeof(TrayId))};
                            object uid=key.GetValue("UID");
                            uint owner=0;
                            if(Guid.TryParse(key.GetValue("IconGuid") as string,out id.Guid) && id.Guid!=Guid.Empty)
                            {
                                if(!Registered(id)) continue;
                                owner=owners.Count==1 ? owners[0] : owners.FirstOrDefault(p=>windows[p].Any(IsWindowVisible));
                                if(owner==0) owner=owners[0];
                            }
                            else if(uid is int)
                            {
                                id.Id=unchecked((uint)(int)uid);
                                foreach(uint pid in owners)
                                {
                                    foreach(var window in windows[pid])
                                    {
                                        id.Window=window;
                                        if(Registered(id)) { owner=pid;break; }
                                    }
                                    if(owner!=0) break;
                                }
                                if(owner==0) continue;
                            }
                            else continue;

                            string identity=id.Guid!=Guid.Empty ? id.Guid.ToString() : id.Window+"/"+id.Id;
                            if(!known.Add(identity)) continue;
                            // A GUID by itself does not tell us which same-name process owns it.
                            bool unique=id.Window!=IntPtr.Zero || owners.Count==1;
                            visit(key,id,owner,name,unique);
                        }
                    }
                    catch(IOException) { }
                    catch(UnauthorizedAccessException) { }
                    catch(Win32Exception) { }
                    catch(InvalidOperationException) { }
                    catch(ArgumentException) { }
                }
            }
        }

        private static readonly uint CurrentPid=GetCurrentPid();
        private static uint GetCurrentPid() { using(var p=Process.GetCurrentProcess()) return (uint)p.Id; }

        internal static bool IsV2rayN(string name)
        {
            return String.Equals(name,"v2rayN",StringComparison.OrdinalIgnoreCase);
        }

        [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(uint processId);

        // v2rayN 7.25.6 App.OnStartup signals this auto-reset event on a second launch.
        // Its dispatcher calls ShowHideWindow(true) and restores WPF rendering and input.
        private static bool WakeV2rayN(uint pid,DateTime started)
        {
            using(var process=OpenProcess(0x1000,false,pid))
            {
                long created,exit,kernel,user;
                uint session,ownSession;
                if(process.IsInvalid || !GetProcessTimes(process,out created,out exit,out kernel,out user) ||
                    created!=started.ToFileTimeUtc() || !ProcessIdToSessionId(pid,out session) ||
                    !ProcessIdToSessionId(CurrentPid,out ownSession) || session!=ownSession) return false;
                var path=ProcessImage(pid);
                if(path==null || !IsV2rayN(Path.GetFileNameWithoutExtension(path))) return false;
                try
                {
                    // The event name is the lowercase MD5 of the exact UTF-8 executable path.
                    string key;
                    using(var md5=MD5.Create())
                        key=BitConverter.ToString(md5.ComputeHash(Encoding.UTF8.GetBytes(path))).Replace("-","").ToLowerInvariant();
                    using(var wake=EventWaitHandle.OpenExisting(key,EventWaitHandleRights.Modify))
                    {
                        AllowSetForegroundWindow(pid);
                        return wake.Set();
                    }
                }
                catch(WaitHandleCannotBeOpenedException) { return false; }
                catch(UnauthorizedAccessException) { return false; }
                catch(CryptographicException) { return false; }
                catch(InvalidOperationException) { return false; }
            }
        }

        internal static bool ActivateTrayOwner(uint pid,DateTime started,string name)
        {
            if(pid==0 || pid==CurrentPid || started==default(DateTime)) return false;
            // Never force-show a hidden v2rayN HWND, even when its event is unavailable.
            if(IsV2rayN(name)) return WakeV2rayN(pid,started);
            var notice=new IslandNotice { TargetProcess=pid,TargetProcessStarted=started,TargetProcessName=name };
            if(IslandNoticeActions.RequestWeChatWake(notice)) return true;
            long best=0;
            EnumWindows((window,state)=>{
                uint owner;
                GetWindowThreadProcessId(window,out owner);
                System.Drawing.Rectangle rect;
                if(owner!=pid || !IsApplicationFrame(window) || GetWindowTextLength(window)==0 ||
                    !GetWindowRect(window,out rect)) return true;
                int width=rect.Width-rect.X,height=rect.Height-rect.Y;
                if(!IsIconic(window) && (width<160 || height<100)) return true;
                long score=(IsWindowVisible(window) ? 1L<<40 : 0)+(long)width*height;
                if(score>best) { best=score;notice.TargetWindow=window; }
                return true;
            },IntPtr.Zero);
            return best>0 && IslandNoticeActions.OwnsWindow(notice) &&
                IslandNoticeActions.Open(notice)==IslandNoticeOpen.Application;
        }
    }
}
