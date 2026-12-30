using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace Qige
{
    // One WPF dispatcher owns a snapshot. Reuse the rank and output buffers for
    // all keystrokes until the library changes or the corresponding page closes.
    internal sealed class CatalogSearch
    {
        internal enum Mode { Panel, Library, Dock }

        [UnmanagedFunctionPointer(CallingConvention.Winapi,CharSet=CharSet.Unicode)]
        internal delegate int Search(string locale,string query,int length,[In] int[] terms,int wordCount,
            string text,int size,[In] int[] starts,int rows,int mode,[Out] byte[] ranks,[Out] int[] indices);
        internal static readonly Search Native=NativeCore.Bind<Search>("qige_search");
        private readonly int[] starts,indices;
        private readonly byte[] ranks;
        private readonly string text;
        private readonly List<Row> rows;
        private readonly Mode mode;

        private CatalogSearch(List<Row> source,Mode kind)
        {
            rows=source;
            mode=kind;
            starts=new int[rows.Count*3+1];
            indices=new int[rows.Count];
            ranks=new byte[rows.Count];
            var data=new StringBuilder();
            for(int i=0;i<rows.Count;i++)
            {
                var row=rows[i];
                data.Append(row.Name);
                starts[i*3+1]=data.Length;
                if(kind==Mode.Panel)
                {
                    var files=row.SearchFileNames;
                    if(files.Length>0) data.Append(files[0]);
                    starts[i*3+2]=data.Length;
                    if(files.Length>1) data.Append(files[1]);
                }
                else
                {
                    starts[i*3+2]=data.Length;
                    data.Append('\n').Append(row.Entry.Target).Append('\n').Append(row.Entry.Category);
                }
                starts[i*3+3]=data.Length;
            }
            text=data.ToString();
        }

        internal static List<Row> Filter(ref CatalogSearch cache,List<Row> rows,Mode mode,string query,string[] terms)
        {
            if(Native==null || rows.Count==0 || terms.Length==0) return null;
            if(cache==null || cache.rows!=rows || cache.mode!=mode) cache=new CatalogSearch(rows,mode);
            var ranges=new int[terms.Length*2];
            int end=0;
            for(int i=0;i<terms.Length;i++)
            {
                int start=query.IndexOf(terms[i],end,StringComparison.Ordinal);
                if(start<0) return null;
                ranges[2*i]=start;
                ranges[2*i+1]=end=start+terms[i].Length;
            }
            int count=Native(CultureInfo.CurrentCulture.Name,query,query.Length,ranges,terms.Length,
                cache.text,cache.text.Length,cache.starts,rows.Count,(int)mode,cache.ranks,cache.indices);
            if(count<0 || count>rows.Count) return null;
            var result=new List<Row>(count);
            for(int i=0;i<count;i++) result.Add(rows[cache.indices[i]]);
            return result;
        }
    }
}
