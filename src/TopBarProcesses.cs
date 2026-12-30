using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace Qige
{
    internal static partial class DockWindows
    {
        // Only collected apps and pins may appear without a taskbar window.
        // Keep these records out of the Dock's window preview and animation lists.
        internal sealed class TopBarProcesses
        {
            private readonly HashSet<string> targets=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            private readonly HashSet<string> names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            private readonly bool packaged;

            internal TopBarProcesses(IEnumerable<AppEntry> entries)
            {
                foreach(var entry in entries)
                {
                    var path=entry.Target;
                    if(path.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase))
                    {
                        var link=LauncherFiles.ReadShortcut(path,false);
                        if(link==null) continue;
                        path=link.Target;
                    }
                    if(entry.IsShellApp) packaged=true;
                    else if(path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))
                        names.Add(Path.GetFileNameWithoutExtension(path));
                    else continue;
                    targets.Add(path);
                }
            }

            internal bool Matches(DockApplication app)
            {
                return targets.Contains(app.Entry.Target) || (app.ShellTarget!=null && targets.Contains(app.ShellTarget));
            }

            internal List<DockApplication> ReadBackground(List<DockApplication> previous)
            {
                var found=new Dictionary<string,DockApplication>(TopBarAppOrder.Keys);
                uint session;
                if(targets.Count==0 || !ProcessIdToSessionId(CurrentPid,out session)) return new List<DockApplication>();
                foreach(var process in Process.GetProcesses())
                using(process)
                {
                    try
                    {
                        uint pid=(uint)process.Id;
                        if(pid==CurrentPid || process.SessionId!=session) continue;
                        bool candidate=names.Contains(process.ProcessName);
                        if(!candidate && !packaged) continue;
                        DateTime started;
                        string shell;
                        var entry=ReadEntry(pid,previous,out started,out shell,candidate ? null : targets);
                        if(entry==null) continue;
                        var app=new DockApplication {Entry=entry,ShellTarget=shell};
                        if(!Matches(app)) continue;
                        string key=TopBarAppOrder.Key(app);
                        DockApplication prior;
                        // Prefer the original instance over later renderer processes.
                        if(found.TryGetValue(key,out prior) && prior.Window.TargetProcessStarted<=started) continue;
                        app.Window=new IslandNotice {TargetProcess=pid,TargetProcessStarted=started,
                            TargetProcessName=Path.GetFileNameWithoutExtension(entry.Target)};
                        found[key]=app;
                    }
                    catch(Win32Exception) { }
                    catch(InvalidOperationException) { }
                    catch(ArgumentException) { }
                    catch(UnauthorizedAccessException) { }
                    catch(NotSupportedException) { }
                }
                return found.Values.OrderBy(app=>app.Entry.Target,TopBarAppOrder.Keys).ToList();
            }

            internal static List<DockApplication> Merge(List<DockApplication> windows,List<DockApplication> background)
            {
                if(background.Count==0) return windows;
                var seen=new HashSet<string>(windows.Select(TopBarAppOrder.Key),TopBarAppOrder.Keys);
                var result=new List<DockApplication>(windows);
                foreach(var app in background)
                    if(seen.Add(TopBarAppOrder.Key(app))) result.Add(app);
                return result;
            }
        }
    }
}
