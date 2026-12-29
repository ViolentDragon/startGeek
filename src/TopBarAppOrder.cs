using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;

namespace Qige
{
    // Only an explicit rearrangement writes a new order. Keep closed apps in their
    // slots and identify packaged apps independently of the installation version.
    [DataContract]
    internal sealed class TopBarAppOrder
    {
        [DataMember] internal List<string> Left;
        [DataMember] internal List<string> Right;
        internal static readonly StringComparer Keys=StringComparer.OrdinalIgnoreCase;

        internal static string Key(DockApplication app)
        {
            var chat=MessageReminders.AppName(app.Entry.Target) ?? MessageReminders.AppName(app.Entry.Name);
            return chat==null ? app.ShellTarget ?? app.Entry.Target : "chat:"+chat;
        }

        internal static TopBarAppOrder Resolve(TopBarAppOrder saved,IEnumerable<string> active)
        {
            var seen=new HashSet<string>(Keys);
            Func<string,bool> add=key=>!String.IsNullOrWhiteSpace(key) && seen.Add(key);
            var result=new TopBarAppOrder { Left=new List<string>(),Right=new List<string>() };
            if(saved!=null)
            {
                if(saved.Left!=null) result.Left.AddRange(saved.Left.Where(add));
                if(saved.Right!=null) result.Right.AddRange(saved.Right.Where(add));
            }
            result.Left.AddRange(active.Where(add));
            return result;
        }

        internal TopBarAppOrder Move(string key,bool right,string before)
        {
            var next=Resolve(this,Enumerable.Empty<string>());
            next.Left.RemoveAll(k=>Keys.Equals(k,key));
            next.Right.RemoveAll(k=>Keys.Equals(k,key));
            var group=right ? next.Right : next.Left;
            int gap=group.FindIndex(k=>Keys.Equals(k,before));
            group.Insert(gap<0 ? group.Count : gap,key);
            return next;
        }
    }
}
