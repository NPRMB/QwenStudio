using System;
using System.IO;
using System.Text;

// One private scratch directory per managed backend. A live launcher keeps
// the marker open exclusively, even if another desktop session starts.
internal sealed class SessionStorage : IDisposable
{
    const string Owner = "QwenDesk temporary session v1 ";
    const string Marker = ".qwendesk-owner";
    readonly string sessions;
    string current;
    FileStream lease;
    public string PythonTemp { get { return Path.Combine(current,"python"); } }
    public string ComfyBase { get { return Path.Combine(current,"comfy"); } }

    public SessionStorage(string root)
    {
        sessions = Path.GetFullPath(Path.Combine(StudioSetup.Data,@"runtime\sessions"));
    }

    static bool Plain(string path)
    {
        return (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0;
    }

    void VerifyRoot()
    {
        var folder = new DirectoryInfo(sessions);
        for (int level=0;level<4;level++,folder=folder.Parent)
            if (folder.Exists && !Plain(folder.FullName))
                throw new IOException("画室临时目录已重定向，已跳过清理。");
    }

    public void Begin()
    {
        VerifyRoot();
        Directory.CreateDirectory(sessions);
        Sweep();
        string id = Guid.NewGuid().ToString("N");
        current = Path.Combine(sessions,id);
        Directory.CreateDirectory(current);
        if (!Plain(current)) throw new IOException("无效的画室临时目录");
        lease = new FileStream(Path.Combine(current,Marker),FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None);
        byte[] stamp = Encoding.ASCII.GetBytes(Owner+id);
        lease.Write(stamp,0,stamp.Length);
        lease.Flush(true);
        Directory.CreateDirectory(PythonTemp);
        Directory.CreateDirectory(ComfyBase);
    }

    // Never follow a link, clear the shared ComfyUI temp directory or delete
    // unfamiliar sessions. In-use files retain their marker for a later retry.
    static void Prune(string path)
    {
        if (!Directory.Exists(path) || !Plain(path)) return;
        foreach (string file in Directory.GetFiles(path))
            if (Plain(file)) File.Delete(file);
        foreach (string sub in Directory.GetDirectories(path)) Prune(sub);
        Directory.Delete(path,false);
    }

    void Retire(string folder)
    {
        try
        {
            string id = Path.GetFileName(folder);
            Guid parsed;
            if (!Guid.TryParseExact(id,"N",out parsed) ||
                !String.Equals(Path.GetDirectoryName(Path.GetFullPath(folder)),sessions,StringComparison.OrdinalIgnoreCase) ||
                !Plain(folder)) return;
            string marker = Path.Combine(folder,Marker);
            if (!File.Exists(marker) || !Plain(marker)) return;
            using (var stream = new FileStream(marker,FileMode.Open,FileAccess.Read,FileShare.None))
            {
                var stamp = Owner+id;
                if (stream.Length!=stamp.Length) return;
                using (var reader = new StreamReader(stream,Encoding.ASCII))
                {
                    if (reader.ReadToEnd()!=stamp) return;
                    Prune(Path.Combine(folder,"python"));
                    Prune(Path.Combine(folder,"comfy"));
                    if (Directory.GetFileSystemEntries(folder).Length!=1) return;
                }
            }
            File.Delete(marker);
            Directory.Delete(folder,false);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public void Sweep()
    {
        try
        {
            VerifyRoot();
            if (!Directory.Exists(sessions)) return;
            foreach (string folder in Directory.GetDirectories(sessions)) Retire(folder);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        if (lease!=null) { lease.Dispose(); lease=null; }
        if (current==null) return;
        try { VerifyRoot(); Retire(current); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        finally { current=null; }
    }
}
