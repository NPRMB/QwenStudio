using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

// Read directory metadata once. A fixed NTFS disk can contain millions of
// entries. Don't construct FileInfo objects or issue a stat for every file.
internal static class LocalDisks
{
    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
    struct Entry
    {
        internal FileAttributes Attributes;
        internal System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Written;
        internal uint High, Low, Reserved1, Reserved2;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)] internal string Name;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=14)] internal string ShortName;
    }
    sealed class SearchHandle:SafeHandleZeroOrMinusOneIsInvalid
    {
        public SearchHandle():base(true){}
        protected override bool ReleaseHandle(){return FindClose(handle);}
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern SearchHandle FindFirstFileEx(string path,int level,out Entry entry,int op,IntPtr filter,int flags);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool FindNextFile(SearchHandle handle,out Entry entry);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool FindClose(IntPtr handle);

    internal static bool FileError(Exception e)
    {
        return e is IOException || e is UnauthorizedAccessException || e is ArgumentException ||
            e is NotSupportedException || e is System.Security.SecurityException;
    }
    internal static bool Normal(FileAttributes flags)
    {
        // Don't descend through symlinks, mount points or cloud placeholders.
        const int RecallOnOpen=0x40000, RecallOnDataAccess=0x400000;
        return (flags & (FileAttributes.ReparsePoint|FileAttributes.Offline|
                         (FileAttributes)(RecallOnOpen|RecallOnDataAccess)))==0;
    }
    internal static bool Excluded(string name)
    {
        return name=="." || name==".." || name.Equals("$RECYCLE.BIN",StringComparison.OrdinalIgnoreCase)
            || name.Equals("System Volume Information",StringComparison.OrdinalIgnoreCase)
            || name.StartsWith(".qwen-stage-",StringComparison.OrdinalIgnoreCase);
    }
    internal static bool Local(string path)
    {
        return !String.IsNullOrEmpty(path) && path.Length>=3 && Char.IsLetter(path[0]) && path[1]==':'
            && (path[2]=='\\'||path[2]=='/') && path.IndexOf(':',2)<0;
    }
    // Validate from root to leaf before opening a manually specified or cached path.
    internal static bool Ordinary(string path,bool staging=false)
    {
        if(!Local(path))return false;
        try{
            var full=Path.GetFullPath(path);
            string part=Path.GetPathRoot(full);
            var kind=new DriveInfo(part).DriveType;
            if(kind!=DriveType.Fixed && kind!=DriveType.Removable)return false;
            foreach(var name in full.Substring(part.Length).Split('\\')){
                if(name.Length==0)continue;
                if(Excluded(name)&&!(staging&&name.StartsWith(".qwen-stage-",StringComparison.OrdinalIgnoreCase)))return false;
                part=Path.Combine(part,name);
                if(!Normal(File.GetAttributes(part)))return false;
            }
            return true;
        }catch(Exception e){if(!FileError(e))throw;return false;}
    }
    internal static string[] FixedRoots(string preferred)
    {
        var roots=new List<string>();
        foreach(var d in DriveInfo.GetDrives()){
            try{if(d.DriveType==DriveType.Fixed && d.IsReady)roots.Add(d.Name);}
            catch(Exception e){if(!FileError(e))throw;}
        }
        string sys=Path.GetPathRoot(Environment.SystemDirectory);
        return roots.OrderBy(r=>String.Equals(r,Path.GetPathRoot(preferred),StringComparison.OrdinalIgnoreCase)?0:
            String.Equals(r,sys,StringComparison.OrdinalIgnoreCase)?2:1).ToArray();
    }
    // Rotate through volume groups, with one reader per physical device.
    // If storage mapping is unavailable keep all unmapped disks on one reader.
    internal static string[][] Devices(string[] roots)
    {
        var disks=new Dictionary<char,int>();
        if(roots.Length>1)try{
            using(var search=new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage",
                "SELECT DriveLetter,DiskNumber FROM MSFT_Partition")){
                search.Options.Timeout=TimeSpan.FromSeconds(3);
                using(var all=search.Get())foreach(ManagementObject v in all)
                    using(v)if(v["DriveLetter"]!=null&&v["DiskNumber"]!=null)
                        disks[Char.ToUpperInvariant(Convert.ToChar(v["DriveLetter"]))]=Convert.ToInt32(v["DiskNumber"]);
            }
        }catch(Exception){disks.Clear();}
        return roots.GroupBy(r=>{int n;return disks.TryGetValue(Char.ToUpperInvariant(r[0]),out n)?n:-1;})
            .Select(group=>group.ToArray()).ToArray();
    }
    // visitor receives parent, leaf and size (-1 for directories). Returning
    // true closes the search handle immediately, including on early completion.
    internal static bool Walk(string root, bool recursive, Func<string,string,long,bool> visit,
        Action<string> entering, Action inaccessible, CancellationToken token)
    {
        if(!Ordinary(root))return false;
        var stack=new Stack<string>();
        stack.Push(Path.GetFullPath(root));
        while(stack.Count>0){
            token.ThrowIfCancellationRequested();
            var dir=stack.Pop();
            if(entering!=null)entering(dir);
            string prefix=dir.EndsWith("\\",StringComparison.Ordinal)?dir:dir+"\\";
            Entry data;
            using(var search=FindFirstFileEx(@"\\?\"+prefix+"*",1,out data,0,IntPtr.Zero,2)){
                if(search.IsInvalid){
                    if(Marshal.GetLastWin32Error()!=2 && inaccessible!=null)inaccessible();
                    continue;
                }
                do{
                    token.ThrowIfCancellationRequested();
                    var name=data.Name;
                    if(!Normal(data.Attributes))continue;
                    if((data.Attributes & FileAttributes.Directory)!=0){
                        if(Excluded(name)||name.EndsWith(".",StringComparison.Ordinal)||name.EndsWith(" ",StringComparison.Ordinal))continue;
                        if(visit(dir,name,-1))return true;
                        if(recursive)stack.Push(prefix+name);
                    }else if(visit(dir,name,((long)data.High<<32)+data.Low))return true;
                }while(FindNextFile(search,out data));
                if(Marshal.GetLastWin32Error()!=18 && inaccessible!=null)inaccessible();
            }
        }
        return false;
    }
}
