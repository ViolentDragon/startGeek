using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace Qige
{
    // Persist only IDs. A new catalogue can add unseen entries or drop unavailable ones
    // without reshuffling items already consumed in this round.
    internal sealed class WallpaperRotation
    {
        private readonly Random random=new Random();
        private readonly string file;
        private readonly HashSet<string> seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private string last;
        private bool loaded;

        internal WallpaperRotation(string file) { this.file=file; }

        internal IEnumerable<string> Candidates(IEnumerable<string> ids,string current=null)
        {
            if(!loaded)
            {
                loaded=true;
                if(file!=null && File.Exists(file))
                {
                    try
                    {
                        var lines=File.ReadAllLines(file);
                        last=lines.FirstOrDefault();
                        seen.UnionWith(lines);
                    }
                    catch(IOException e) { Trace.TraceWarning(e.Message); }
                    catch(UnauthorizedAccessException e) { Trace.TraceWarning(e.Message); }
                }
            }

            var skip=current ?? last;
            var pool=ids.Where(id=>!String.Equals(id,skip,StringComparison.OrdinalIgnoreCase)).ToList();
            var next=new List<string>();
            // Draw without replacement. Validate lazily, so an invalid project cannot
            // block the next round and each click reads only the metadata it needs.
            while(pool.Count>0)
            {
                int i=random.Next(pool.Count);
                string id=pool[i];
                pool[i]=pool[pool.Count-1];
                pool.RemoveAt(pool.Count-1);
                if(seen.Contains(id)) next.Add(id);
                else yield return id;
            }
            // A query may briefly report an older wallpaper while the engine is switching.
            // Prefer any other playable entry to the last one sent at the round boundary.
            string deferred=null;
            foreach(var id in next)
            {
                if(String.Equals(id,last,StringComparison.OrdinalIgnoreCase)) deferred=id;
                else yield return id;
            }
            if(deferred!=null) yield return deferred;
        }

        internal void Record(string id)
        {
            // The first successful selection from the previous round starts the next.
            if(seen.Contains(id)) seen.Clear();
            seen.Add(id);
            last=id;
            if(file==null) return;

            string temp=file+".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                File.WriteAllLines(temp,new[]{last}.Concat(seen.Where(item=>item!=last)));
                if(File.Exists(file)) File.Replace(temp,file,null);
                else File.Move(temp,file);
            }
            catch(IOException e) { Trace.TraceWarning(e.Message); }
            catch(UnauthorizedAccessException e) { Trace.TraceWarning(e.Message); }
        }
    }
}
