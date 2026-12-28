using System;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Xml;

namespace Qige
{
    // Keep library.json and its backups self-contained. Copy large wallpaper bytes directly
    // to/from the JSON reader instead of materializing a complete UTF-16 Base64 string.
    internal static class LibraryWallpaper
    {
        private const int Threshold=128*1024;
        private const int Block=12*1024; // Multiple of three: only the last block has padding.
        private static readonly string[] Field={"Settings","Appearance","BackgroundPng"};

        internal static LibraryData Read(DataContractJsonSerializer serializer,FileStream input)
        {
            if(input.Length<Threshold || !HasWallpaper(input)) return (LibraryData)serializer.ReadObject(input);
            try
            {
                using(var metadata=new MemoryStream())
                {
                    byte[] image=Copy(input,metadata,null);
                    metadata.Position=0;
                    var data=(LibraryData)serializer.ReadObject(metadata);
                    if(image!=null && data!=null && data.Settings!=null && data.Settings.Appearance!=null)
                        data.Settings.Appearance.WallpaperBytes=image;
                    return data;
                }
            }
            catch(Exception ex)
            {
                // The original serializer also preserves unreadable images and legacy JSON.
                if(!(ex is XmlException || ex is FormatException || ex is SerializationException ||
                    ex is ArgumentException || ex is InvalidOperationException)) throw;
                using(var retry=File.OpenRead(input.Name)) return (LibraryData)serializer.ReadObject(retry);
            }
        }

        // A large app list without a wallpaper needs no metadata copy. The ordinary reader
        // handles noncanonical whitespace/escapes as well as libraries from older versions.
        private static bool HasWallpaper(FileStream input)
        {
            const string key="\"BackgroundPng\":\"";
            var buffer=new byte[16384];
            int matched=0,read;
            try
            {
                while((read=input.Read(buffer,0,buffer.Length))>0)
                    for(int i=0;i<read;i++)
                    {
                        if(buffer[i]==key[matched]) matched++;
                        else matched=buffer[i]==key[0] ? 1 : 0;
                        if(matched==key.Length) return true;
                    }
                return false;
            }
            finally { input.Position=0; }
        }

        internal static void Write(DataContractJsonSerializer serializer,Stream output,LibraryData data)
        {
            var appearance=data.Settings==null ? null : data.Settings.Appearance;
            var image=appearance==null ? null : appearance.WallpaperBytes;
            if(image==null || image.Length<Threshold)
            {
                serializer.WriteObject(output,data);
                return;
            }
            var copy=data.Copy();
            copy.Settings=data.Settings.Copy();
            copy.Settings.Appearance=appearance.Copy();
            copy.Settings.Appearance.WallpaperBytes=new byte[0];
            using(var metadata=new MemoryStream())
            {
                serializer.WriteObject(metadata,copy);
                metadata.Position=0;
                if(Copy(metadata,output,image)==null) throw new SerializationException("无法保存壁纸数据。");
            }
        }

        private static byte[] Copy(Stream source,Stream target,byte[] image)
        {
            using(var reader=JsonReaderWriterFactory.CreateJsonReader(source,XmlDictionaryReaderQuotas.Max))
            using(var writer=JsonReaderWriterFactory.CreateJsonWriter(target,System.Text.Encoding.UTF8,false))
            {
                reader.MoveToContent();
                var result=CopyObject(reader,writer,0,image,source.Length);
                if(!reader.EOF) throw new SerializationException("收纳库格式不正确。");
                return result;
            }
        }

        private static byte[] CopyObject(XmlDictionaryReader reader,XmlDictionaryWriter writer,int depth,byte[] image,long length)
        {
            writer.WriteStartElement(reader.LocalName);
            writer.WriteAttributes(reader,true);
            reader.MoveToElement();
            reader.ReadStartElement();
            byte[] result=null;
            while(reader.IsStartElement())
            {
                if(reader.LocalName!=Field[depth] || result!=null ||
                    reader.GetAttribute("type")!=(depth<Field.Length-1 ? "object" : "string"))
                    writer.WriteNode(reader,true);
                else if(depth<Field.Length-1) result=CopyObject(reader,writer,depth+1,image,length);
                else if(image==null)
                {
                    using(var bytes=new MemoryStream((int)Math.Min(8388608,length/4*3)))
                    {
                        int count;
                        var block=new byte[Block];
                        while((count=reader.ReadElementContentAsBase64(block,0,block.Length))>0)
                            bytes.Write(block,0,count);
                        result=bytes.ToArray();
                    }
                }
                else
                {
                    reader.Skip();
                    writer.WriteStartElement(Field[depth]);
                    for(int i=0;i<image.Length;i+=Block)
                        writer.WriteBase64(image,i,Math.Min(Block,image.Length-i));
                    writer.WriteEndElement();
                    result=image;
                }
            }
            reader.ReadEndElement();
            writer.WriteEndElement();
            return result;
        }
    }
}
