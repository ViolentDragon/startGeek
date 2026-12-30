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
            private readonly ProcessScan scanner;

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
                scanner=new ProcessScan(names.Select(n=>n+".exe"));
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
                foreach(var process in Candidates(session))
                {
                    try
                    {
                        uint pid=process.Key;
                        bool candidate=process.Value;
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

            private IEnumerable<KeyValuePair<uint,bool>> Candidates(uint session)
            {
                uint[] pairs;
                int count=scanner.Read(session,CurrentPid,packaged,out pairs);
                if(count>=0)
                {
                    for(int i=0;i<count;i++)
                        yield return new KeyValuePair<uint,bool>(pairs[2*i],pairs[2*i+1]!=0);
                    yield break;
                }
                // Compatibility path for 32-bit hosts or policies blocking native modules.
                foreach(var process in Process.GetProcesses())
                using(process)
                {
                    uint pid=(uint)process.Id;
                    bool candidate;
                    try
                    {
                        if(pid==CurrentPid || process.SessionId!=session) continue;
                        candidate=names.Contains(process.ProcessName);
                    }
                    catch(Win32Exception) { continue; }
                    catch(InvalidOperationException) { continue; }
                    if(candidate || packaged) yield return new KeyValuePair<uint,bool>(pid,candidate);
                }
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
