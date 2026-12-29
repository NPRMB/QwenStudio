using Microsoft.Win32.SafeHandles;
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;

// Only successful catalog matches are remembered. This index is a search
// hint, never permission to install a file. Install always calls Match.
internal sealed class ResourceIndex
{
    public sealed class Hint
    {
        public string Path, Stamp, Sha;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Basic { public long Created,Accessed,Written,Changed; public uint Flags; }
    [StructLayout(LayoutKind.Sequential)]
    struct Info
    {
        public uint Flags;
        public System.Runtime.InteropServices.ComTypes.FILETIME Created,Accessed,Written;
        public uint Volume, High, Low, Links, IdHigh, IdLow;
    }
    [DllImport("kernel32.dll")]
    static extern bool GetFileInformationByHandleEx(SafeFileHandle handle,int kind,out Basic basic,uint size);
    [DllImport("kernel32.dll")]
    static extern bool GetFileInformationByHandle(SafeFileHandle handle,out Info info);
    internal static string Stamp(FileStream file)
    {
        Basic b;
        Info i;
        if(!GetFileInformationByHandleEx(file.SafeFileHandle,0,out b,(uint)Marshal.SizeOf(typeof(Basic)))||
            !GetFileInformationByHandle(file.SafeFileHandle,out i)||b.Changed==0)return "";
        return String.Join("-",i.Volume,i.IdHigh,i.IdLow,i.High,i.Low,b.Created,b.Written,b.Changed);
    }
    internal static string Stamp(string path)
    {
        try{using(var f=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read))return Stamp(f);}
        catch(Exception e){if(!LocalDisks.FileError(e))throw;return "";}
    }
    readonly string file;
    bool dirty;
    Dictionary<string,Hint> hints=new Dictionary<string,Hint>();
    internal ResourceIndex(string path)
    {
        file=path;
        if(String.IsNullOrEmpty(file))return;
        try{
            if(!LocalDisks.Ordinary(file)||new FileInfo(file).Length>65536)return;
            var all=new JavaScriptSerializer().Deserialize<Dictionary<string,Hint>>(File.ReadAllText(file));
            if(all==null)return;
            foreach(var asset in Catalog.All){
                Hint h;
                if(all.TryGetValue(asset.Id,out h)&&h!=null && h.Sha==asset.Sha256 && LocalDisks.Local(h.Path)
                    && h.Path.Length<1024 && h.Stamp!=null && h.Stamp.Length<256)hints[asset.Id]=h;
            }
        }catch(Exception){hints.Clear();}
    }
    internal Hint Get(Asset a)
    {
        Hint hint;
        return hints.TryGetValue(a.Id,out hint)?hint:null;
    }
    internal bool Unchanged(Asset a,string path)
    {
        var hint=Get(a);
        return hint!=null && !String.IsNullOrEmpty(hint.Stamp)
            && String.Equals(path,hint.Path,StringComparison.OrdinalIgnoreCase) && Stamp(path)==hint.Stamp;
    }
    internal void Remember(Item item,string stamp)
    {
        var prior=Get(item.Asset);
        if(prior!=null&&prior.Path==item.Path&&prior.Stamp==(stamp??""))return;
        dirty=true;
        hints[item.Asset.Id]=new Hint{Path=item.Path,Sha=item.Asset.Sha256,Stamp=stamp??""};
    }
    internal void Save()
    {
        if(!dirty||String.IsNullOrEmpty(file)||hints.Count==0)return;
        string tmp=null;
        try{
            if(!LocalDisks.Ordinary(Path.GetDirectoryName(file)))return;
            if(File.Exists(file)&&(!LocalDisks.Ordinary(file)||new FileInfo(file).Length>65536))return;
            var name=file+"."+Guid.NewGuid().ToString("N")+".tmp";
            using(var fs=new FileStream(name,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                tmp=name;
                using(var writer=new StreamWriter(fs,new UTF8Encoding(false)))
                    writer.Write(new JavaScriptSerializer().Serialize(hints));
            }
            if(File.Exists(file))File.Replace(tmp,file,null);
            else File.Move(tmp,file);
            tmp=null;
        }catch(Exception){/* A read-only launcher still works without an index. */}
        finally{if(tmp!=null)try{File.Delete(tmp);}catch(IOException){}catch(UnauthorizedAccessException){}}
    }
}
