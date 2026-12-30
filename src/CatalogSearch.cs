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
        // Settings take a title/keyword pair, never a row's file and category.
        private const int SettingsMode=3;

        [UnmanagedFunctionPointer(CallingConvention.Winapi,CharSet=CharSet.Unicode)]
        internal delegate int Search(string locale,string query,int length,[In] int[] terms,int wordCount,
            string text,int size,[In] int[] starts,int rows,int mode,[Out] byte[] ranks,[Out] int[] indices);
        internal static readonly Search Native=NativeCore.Bind<Search>("qige_search");
        private readonly int[] starts,indices;
        private readonly byte[] ranks;
        private readonly string text;
        private readonly List<Row> rows;
        private readonly int mode;

        private CatalogSearch(int count,int kind)
        {
            mode=kind;
            starts=new int[count*3+1];
            indices=new int[count];
            ranks=new byte[count];
        }

        private CatalogSearch(List<Row> source,Mode kind) : this(source.Count,(int)kind)
        {
            rows=source;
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

        internal CatalogSearch(List<SettingsFinder.Result> source) : this(source.Count,SettingsMode)
        {
            var data=new StringBuilder();
            for(int i=0;i<source.Count;i++)
            {
                data.Append(source[i].Title);
                starts[i*3+1]=starts[i*3+2]=data.Length;
                data.Append(source[i].Keywords);
                starts[i*3+3]=data.Length;
            }
            text=data.ToString();
        }

        internal List<T> Match<T>(List<T> source,string query,string[] terms)
        {
            if(source.Count!=indices.Length || source.Count==0 || terms.Length==0 || Native==null) return null;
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
                text,text.Length,starts,source.Count,mode,ranks,indices);
            if(count<0 || count>source.Count) return null;
            var result=new List<T>(count);
            for(int i=0;i<count;i++) result.Add(source[indices[i]]);
            return result;
        }

        internal static List<Row> Filter(ref CatalogSearch cache,List<Row> rows,Mode mode,string query,string[] terms)
        {
            if(Native==null || rows.Count==0 || terms.Length==0) return null;
            if(cache==null || cache.rows!=rows || cache.mode!=(int)mode) cache=new CatalogSearch(rows,mode);
            return cache.Match(rows,query,terms);
        }
    }
}
