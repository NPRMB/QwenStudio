using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

internal static partial class TextAssets
{
    static readonly Lazy<Dictionary<string, Dictionary<string,string>>> RuntimeFiles =
        new Lazy<Dictionary<string, Dictionary<string,string>>>(delegate {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("DirectorAssets.runtime-b13810.json"))
            using (var reader = new StreamReader(stream))
                return new JavaScriptSerializer().Deserialize<Dictionary<string, Dictionary<string,string>>>(reader.ReadToEnd());
        });

    internal static bool RuntimeMatches(string exe, string kind, bool full, Action<string,int> progress,
        CancellationToken token, bool allowCache = false)
    {
        if (!IsPlainCandidateFile(exe)) return false;
        Dictionary<string,string> files;
        if (!RuntimeFiles.Value.TryGetValue(kind.ToLowerInvariant(),out files)) return false;
        string folder = Path.GetDirectoryName(exe);
        foreach (var entry in files)
        {
            token.ThrowIfCancellationRequested();
            string path = Path.Combine(folder,entry.Key);
            if (!IsPlainCandidateFile(path) || new FileInfo(path).Length < 512) return false;
            string error;
            if (full && !VerifySingleFileSha256(path,0,entry.Value,allowCache,progress,token,out error)) return false;
        }
        return true;
    }

    // Only reuse a receipt for the same file ID, volume, length, creation,
    // write and change timestamps and pinned digest. Never cache user prompts.
    static bool ValidReceipt(string stamp, string digest, bool save)
    {
        try
        {
            if (digest.Length != 64 || StudioSetup.Active == null || string.IsNullOrWhiteSpace(StudioSetup.Home)) return false;
            if (new DriveInfo(Path.GetPathRoot(stamp.Split('|')[0])).DriveFormat != "NTFS") return false;
            string folder = Path.Combine(StudioSetup.Config,"VerifiedFiles");
            if (!Directory.Exists(StudioSetup.Config) || !LocalDisks.Ordinary(StudioSetup.Config)) return false;
            if (save) Directory.CreateDirectory(folder);
            if (!Directory.Exists(folder) || !LocalDisks.Ordinary(folder)) return false;
            string path = Path.Combine(folder,digest+".bin");
            var data = Encoding.UTF8.GetBytes("QwenStudio-v1|" + stamp + "|" + digest);
            if (!save)
            {
                if (!IsPlainCandidateFile(path) || new FileInfo(path).Length>8192) return false;
                return ProtectedData.Unprotect(File.ReadAllBytes(path),null,DataProtectionScope.CurrentUser).SequenceEqual(data);
            }
            string tmp = path+"."+Guid.NewGuid().ToString("N");
            File.WriteAllBytes(tmp, ProtectedData.Protect(data,null,DataProtectionScope.CurrentUser));
            if (File.Exists(path)) File.Replace(tmp,path,null);
            else File.Move(tmp,path);
        }
        catch (Exception) { /* Cache unavailable: verify the original file instead. */ }
        return false;
    }
}