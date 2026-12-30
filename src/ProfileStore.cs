using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using Microsoft.Win32.SafeHandles;

namespace Qige
{
    // Typed adapters only. The native codec owns the JSON syntax, escaping,
    // wallpaper conversion, I/O buffers and atomic commit. Only declared
    // DataMember fields are reachable, never a type supplied in an input file.
    internal static class ProfileStore
    {
        private enum Kind { End, Object, Array, Text, Integer, Boolean, Null, Real, Image }
        private delegate int Visit(IntPtr key,int id,Kind kind,IntPtr value,int length,long number);
        private delegate int Produce(IntPtr writer);
        private delegate int Decode(SafeFileHandle file,long size,Visit visit);
        private delegate int Encode(SafeFileHandle file,Produce produce);
        [UnmanagedFunctionPointer(CallingConvention.Winapi,CharSet=CharSet.Unicode)]
        private delegate int Scalar(IntPtr writer,string name,int n,Kind kind,string value,int length,long number);
        [UnmanagedFunctionPointer(CallingConvention.Winapi,CharSet=CharSet.Unicode)]
        private delegate int Binary(IntPtr writer,string name,int n,Kind kind,byte[] value,int length,long number);
        [UnmanagedFunctionPointer(CallingConvention.Winapi,CharSet=CharSet.Unicode)]
        private delegate int CommitFile(string temporary,string destination,string backup);
        private static readonly Decode ReadFile=NativeCore.Bind<Decode>("qige_json_read");
        private static readonly Encode WriteFile=NativeCore.Bind<Encode>("qige_json_write");
        private static readonly Scalar Put=NativeCore.Bind<Scalar>("qige_json_value");
        private static readonly Binary PutBytes=NativeCore.Bind<Binary>("qige_json_value");
        private static readonly CommitFile Replace=NativeCore.Bind<CommitFile>("qige_commit_file");
        internal static bool Available { get {return ReadFile!=null && WriteFile!=null && Put!=null && PutBytes!=null && Replace!=null;} }

        internal static void Commit(string temp,string destination,string backup=null)
        {
            if(Replace==null || temp.Length>=260 || destination.Length>=260 || (backup!=null && backup.Length>=260))
            {
                if(File.Exists(destination)) File.Replace(temp,destination,backup);
                else File.Move(temp,destination);
                return;
            }
            int error=Replace(temp,destination,backup);
            if(error==0) return;
            var reason=new System.ComponentModel.Win32Exception(error);
            if(error==5) throw new UnauthorizedAccessException(reason.Message,reason);
            throw new IOException(reason.Message,reason);
        }

        private sealed class Member
        {
            internal string Name;
            internal Type Type;
            internal bool Omit;
            internal object Default;
            internal PropertyInfo Property;
            internal FieldInfo Field;
            internal object Get(object target) {return Field!=null ? Field.GetValue(target) : Property.GetValue(target,null);}
            internal void Set(object target,object value)
            {
                if(Field!=null) Field.SetValue(target,value);
                else Property.SetValue(target,value,null);
            }
        }
        private static readonly Dictionary<Type,Dictionary<string,Member>> contracts=new Dictionary<Type,Dictionary<string,Member>>();
        private static Dictionary<string,Member> Contract(Type type)
        {
            lock(contracts)
            {
                Dictionary<string,Member> result;
                if(contracts.TryGetValue(type,out result)) return result;
                result=new Dictionary<string,Member>(StringComparer.Ordinal);
                foreach(var candidate in type.GetMembers(BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance))
                {
                    var field=candidate as FieldInfo;
                    var prop=candidate as PropertyInfo;
                    if(field==null && prop==null) continue;
                    var attr=candidate.GetCustomAttribute<DataMemberAttribute>();
                    if(attr==null) continue;
                    var item=new Member {Field=field,Property=prop,Name=attr.Name ?? candidate.Name,
                        Type=field!=null ? field.FieldType : prop.PropertyType,Omit=!attr.EmitDefaultValue};
                    if(item.Omit && item.Type.IsValueType) item.Default=Activator.CreateInstance(item.Type);
                    result.Add(item.Name,item);
                }
                if(result.Count==0) throw new NotSupportedException(type.Name);
                contracts.Add(type,result);
                return result;
            }
        }

        private sealed class Pair<K,V>
        {
            [DataMember] public K Key {get;set;}
            [DataMember] public V Value {get;set;}
        }
        private struct Frame
        {
            internal object Item;
            internal Type Element;
            internal Dictionary<string,Member> Members;
            internal HashSet<string> Seen;
            internal int Fields;
        }
        private sealed class Input
        {
            internal Type Root;
            internal object Value;
            private readonly Frame[] stack=new Frame[32];
            private int depth;
            private string category;

            private static string Text(IntPtr p,int n) {return n==0 ? String.Empty : Marshal.PtrToStringUni(p,n);}
            private int Entry(AppEntry item,int id,Kind kind,IntPtr p,int n,long number)
            {
                if(id>=0 || id< -8) return 0;
                int bit=1<<(-id);
                if((stack[depth-1].Fields&bit)!=0) return 0;
                stack[depth-1].Fields|=bit;
                if(id==-4 && kind==Kind.Image)
                {
                    item.IconBytes=CopyImage(p,n);
                }
                else if(id>=-4)
                {
                    if(kind!=Kind.Text && kind!=Kind.Null) return 0;
                    string value=kind==Kind.Null ? null : Text(p,n);
                    if(id==-1) item.Target=value;
                    else if(id==-2) item.Name=value;
                    else if(id==-3) item.Category=category==value ? category : (category=value);
                    else item.IconPng=value;
                }
                else if(id==-8)
                {
                    if(kind!=Kind.Integer) return 0;
                    item.LastOpenedUtcTicks=number;
                }
                else
                {
                    if(kind!=Kind.Boolean) return 0;
                    if(id==-5) item.KeepOnPanel=number!=0;
                    else if(id==-6) item.IsNew=number!=0;
                    else item.AllOnly=number!=0;
                }
                return 1;
            }
            private static byte[] CopyImage(IntPtr p,int n)
            {
                var buffer=new byte[n];
                if(n>0) Marshal.Copy(p,buffer,0,n);
                return buffer;
            }
            private static object Number(Type type,long number)
            {
                if(type==typeof(long)) return number;
                if(type==typeof(int)) return checked((int)number);
                if(type==typeof(uint)) return checked((uint)number);
                if(type==typeof(byte)) return checked((byte)number);
                if(type==typeof(double)) return (double)number;
                if(type.IsEnum) return Enum.ToObject(type,checked((int)number));
                throw new FormatException();
            }
            internal int Accept(IntPtr key,int id,Kind kind,IntPtr p,int n,long number)
            {
                // Do not propagate a CLR exception through a native frame.
                try
                {
                    if(kind==Kind.End)
                    {
                        if(depth==0) return 0;
                        var last=stack[--depth];
                        stack[depth]=default(Frame);
                        if(depth>0 && stack[depth-1].Item is IDictionary)
                        {
                            if(last.Seen==null || last.Seen.Count!=2) return 0;
                            ((IDictionary)stack[depth-1].Item).Add(last.Members["Key"].Get(last.Item),last.Members["Value"].Get(last.Item));
                        }
                        return 1;
                    }
                    Frame parent=depth==0 ? default(Frame) : stack[depth-1];
                    var app=parent.Item as AppEntry;
                    if(app!=null) return Entry(app,id,kind,p,n,number);
                    if(id<0) return 0;
                    Member field=null;
                    Type type=Root;
                    if(parent.Element!=null)
                    {
                        if(id!=0) return 0;
                        type=parent.Element;
                    }
                    else if(depth>0)
                    {
                        if(id==0) return 0;
                        string name=Marshal.PtrToStringAnsi(key,id);
                        if(!parent.Members.TryGetValue(name,out field) || !parent.Seen.Add(name)) return 0;
                        type=field.Type;
                    }
                    if(kind==Kind.Null && type.IsValueType && Nullable.GetUnderlyingType(type)==null) return 0;
                    type=Nullable.GetUnderlyingType(type) ?? type;
                    object value;
                    switch(kind)
                    {
                        case Kind.Object:
                            if(type==typeof(AppEntry)) value=new AppEntry();
                            else if(type==typeof(string) || type.IsValueType || typeof(IEnumerable).IsAssignableFrom(type)) return 0;
                            // DataContract does not run constructors. In older libraries a missing
                            // Dock.Material is Glass even though a newly created Dock uses Clear.
                            else value=FormatterServices.GetUninitializedObject(type);
                            break;
                        case Kind.Array:
                            if(!type.IsGenericType || (type.GetGenericTypeDefinition()!=typeof(List<>) &&
                                type.GetGenericTypeDefinition()!=typeof(Dictionary<,>))) return 0;
                            value=Activator.CreateInstance(type);
                            break;
                        case Kind.Null: value=null; break;
                        case Kind.Text: if(type!=typeof(string)) return 0; value=Text(p,n); break;
                        case Kind.Boolean: if(type!=typeof(bool)) return 0; value=number!=0; break;
                        case Kind.Integer: value=Number(type,number); break;
                        case Kind.Real:
                            if(type!=typeof(double)) return 0;
                            value=Double.Parse(Marshal.PtrToStringAnsi(p,n),NumberStyles.Float,CultureInfo.InvariantCulture);
                            break;
                        case Kind.Image:
                            if(!(parent.Item is AppearanceSettings) || field==null || field.Name!="BackgroundPng") return 0;
                            ((AppearanceSettings)parent.Item).WallpaperBytes=CopyImage(p,n);
                            return 1;
                        default: return 0;
                    }
                    if(depth==0) Value=value;
                    else if(field!=null) field.Set(parent.Item,value);
                    else if(parent.Item is IList) ((IList)parent.Item).Add(value);
                    else if(kind!=Kind.Object) return 0;
                    if(kind==Kind.Object || kind==Kind.Array)
                    {
                        var frame=new Frame { Item=value };
                        if(kind==Kind.Array)
                        {
                            var args=type.GetGenericArguments();
                            frame.Element=args.Length==1 ? args[0] : typeof(Pair<,>).MakeGenericType(args);
                        }
                        else if(type!=typeof(AppEntry))
                        {
                            frame.Members=Contract(type);
                            frame.Seen=new HashSet<string>(StringComparer.Ordinal);
                        }
                        stack[depth++]=frame;
                    }
                    return 1;
                }
                catch(Exception) { return 0; }
            }
        }

        internal static bool TryRead<T>(FileStream source,out T result) where T:class
        {
            result=null;
            if(ReadFile==null || source.Position!=0) return false;
            var reader=new Input {Root=typeof(T)};
            if(ReadFile(source.SafeFileHandle,source.Length,reader.Accept)!=0 && reader.Value is T)
            {
                result=(T)reader.Value;
                return true;
            }
            source.Seek(0,SeekOrigin.Begin);
            return false;
        }

        private sealed class Output
        {
            internal object Root;
            private IntPtr writer;
            internal int Send(IntPtr cursor)
            {
                writer=cursor;
                try { Write(null,Root); return 1; }
                catch(Exception) { return 0; }
                finally { writer=IntPtr.Zero; }
            }
            private void SendValue(string key,Kind kind,string text=null,long number=0)
            {
                if(Put(writer,key,key==null?0:key.Length,kind,text,text==null?0:text.Length,number)==0)
                    throw new IOException();
            }
            private void StringValue(string key,string value)
            {
                SendValue(key,value==null ? Kind.Null : Kind.Text,value);
            }
            private void Image(string key,byte[] bytes)
            {
                if(PutBytes(writer,key,key.Length,Kind.Image,bytes,bytes.Length,0)==0) throw new IOException();
            }
            private void Write(string name,object value)
            {
                if(value==null){SendValue(name,Kind.Null);return;}
                var entry=value as AppEntry;
                if(entry!=null)
                {
                    SendValue(name,Kind.Object);
                    StringValue("Target",entry.Target);
                    StringValue("Name",entry.Name);
                    StringValue("Category",entry.Category);
                    if(entry.IconBytes!=null) Image("IconPng",entry.IconBytes);
                    else if(entry.IconPng!=null) StringValue("IconPng",entry.IconPng);
                    if(entry.IsNew) SendValue("IsNew",Kind.Boolean,null,1);
                    if(entry.AllOnly) SendValue("AllOnly",Kind.Boolean,null,1);
                    if(entry.KeepOnPanel) SendValue("KeepOnPanel",Kind.Boolean,null,1);
                    if(entry.LastOpenedUtcTicks!=0) SendValue("LastOpenedUtcTicks",Kind.Integer,null,entry.LastOpenedUtcTicks);
                    SendValue(null,Kind.End);
                    return;
                }
                if(value is string) {StringValue(name,(string)value);return;}
                if(value is bool) {SendValue(name,Kind.Boolean,null,(bool)value ? 1 : 0);return;}
                if(value is double) {SendValue(name,Kind.Real,((double)value).ToString("R",CultureInfo.InvariantCulture));return;}
                if(value is int || value is uint || value is long || value is byte || value is Enum)
                {
                    SendValue(name,Kind.Integer,null,Convert.ToInt64(value,CultureInfo.InvariantCulture));
                    return;
                }
                var dictionary=value as IDictionary;
                var list=value as IList;
                if(dictionary!=null || list!=null)
                {
                    SendValue(name,Kind.Array);
                    if(dictionary!=null)
                        foreach(DictionaryEntry pair in dictionary)
                        {
                            SendValue(null,Kind.Object);
                            Write("Key",pair.Key);
                            Write("Value",pair.Value);
                            SendValue(null,Kind.End);
                        }
                    else foreach(var item in list) Write(null,item);
                    SendValue(null,Kind.End);
                    return;
                }
                SendValue(name,Kind.Object);
                foreach(var member in Contract(value.GetType()).Values)
                {
                    if(value is AppearanceSettings && member.Name=="BackgroundPng")
                    {
                        var image=((AppearanceSettings)value).WallpaperBytes;
                        if(image!=null)
                        {
                            Image(member.Name,image);
                            continue;
                        }
                    }
                    var field=member.Get(value);
                    if(!member.Omit || !Object.Equals(member.Default,field)) Write(member.Name,field);
                }
                SendValue(null,Kind.End);
            }
        }

        internal static bool TryWrite(FileStream output,object value)
        {
            if(!Available || output.Position!=0 || output.Length!=0) return false;
            var encoder=new Output {Root=value};
            if(WriteFile(output.SafeFileHandle,encoder.Send)!=0) return true;
            output.Seek(0,SeekOrigin.Begin);
            output.SetLength(0);
            return false;
        }
    }
}
