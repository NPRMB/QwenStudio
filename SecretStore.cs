using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

internal sealed class SecretStore
{
    public const string SecretFileName = "director.secret";
    static readonly byte[] Entropy = Encoding.UTF8.GetBytes("QwenStudio.Director.ApiKey.v1");
    static readonly Regex AuthHeaderRegex = new Regex(@"(?i)(Authorization\s*:\s*Bearer\s+)([^\s""'\r\n,;]+)", RegexOptions.Compiled);
    static readonly Regex BearerTokenRegex = new Regex(@"(?i)(Bearer\s+)([^\s""'\r\n,;]{6,})", RegexOptions.Compiled);
    static readonly Regex SkKeyRegex = new Regex(@"(?i)\b(sk-[A-Za-z0-9_\-]{8,})\b", RegexOptions.Compiled);

    readonly object gate = new object();
    readonly string configDir;
    readonly string secretPath;
    string sessionKey = "";
    string boundEndpoint = "";
    bool explicitKey;
    byte[] KeyEntropy { get { return boundEndpoint == "" ? Entropy : Encoding.UTF8.GetBytes("QwenStudio.Director.v2|" + boundEndpoint); } }

    public void Bind(string endpoint)
    {
        lock (gate)
        {
            if (boundEndpoint == endpoint) return;
            sessionKey = "";
            explicitKey = false;
            boundEndpoint = endpoint;
        }
    }
    public string KeyFor(string endpoint)
    {
        lock (gate) return endpoint != "" && boundEndpoint == endpoint ? GetEffectiveKey() : "";
    }

    public SecretStore(string configDir)
    {
        if (string.IsNullOrWhiteSpace(configDir))
        {
            this.configDir = "";
            this.secretPath = "";
        }
        else
        {
            this.configDir = Path.GetFullPath(configDir);
            this.secretPath = Path.Combine(this.configDir, SecretFileName);
        }
    }

    public bool HasPersistedKey
    {
        get
        {
            lock (gate)
            {
                return PersistedFileReadable();
            }
        }
    }

    public bool HasEffectiveKey
    {
        get
        {
            return !string.IsNullOrEmpty(GetEffectiveKey());
        }
    }

    public string GetEffectiveKey()
    {
        lock (gate)
        {
            if (explicitKey || !string.IsNullOrEmpty(sessionKey)) return sessionKey;
            return TryReadPersistedKeyLocked();
        }
    }

    public void SetSessionKey(string apiKey)
    {
        lock (gate)
        {
            explicitKey = true;
            sessionKey = string.IsNullOrWhiteSpace(apiKey) ? "" : apiKey.Trim();
        }
    }

    public void SavePersistedKey(string apiKey)
    {
        string trimmed = string.IsNullOrWhiteSpace(apiKey) ? "" : apiKey.Trim();
        if (trimmed.Length == 0)
            throw new ArgumentException("API Key 不能为空。", "apiKey");
        if (string.IsNullOrEmpty(secretPath))
            throw new InvalidOperationException("未指定配置目录，无法保存加密凭据。");

        lock (gate)
        {
            EnsurePlainDirectoryLocked(configDir);
            byte[] plain = Encoding.UTF8.GetBytes(trimmed);
            byte[] cipher = null;
            string tmp = secretPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                cipher = ProtectedData.Protect(plain, KeyEntropy, DataProtectionScope.CurrentUser);
                File.WriteAllBytes(tmp, cipher);
                if (File.Exists(secretPath))
                {
                    if (!IsPlainPath(secretPath))
                        throw new IOException("凭据文件路径异常，已中止写入。");
                    File.Replace(tmp, secretPath, null);
                }
                else
                {
                    File.Move(tmp, secretPath);
                }
                sessionKey = trimmed;
            }
            catch
            {
                DeleteFileQuietly(tmp);
                throw;
            }
            finally
            {
                Array.Clear(plain, 0, plain.Length);
                if (cipher != null) Array.Clear(cipher, 0, cipher.Length);
            }
        }
    }

    public void DeletePersistedKeyOnly()
    {
        lock (gate)
        {
            // Keep the current key alive in RAM for this session when unchecking Remember.
            if (string.IsNullOrEmpty(sessionKey))
                sessionKey = TryReadPersistedKeyLocked();
            DeletePersistedFileLocked();
        }
    }

    public void ClearAllKeys()
    {
        lock (gate)
        {
            sessionKey = "";
            explicitKey = true; // a locked file that survives deletion must not revive a cleared key
            DeletePersistedFileLocked();
        }
    }

    public void ClearSessionOnly()
    {
        lock (gate)
        {
            sessionKey = "";
        }
    }

    public static string Mask(string text, params string[] secrets)
    {
        if (string.IsNullOrEmpty(text)) return text ?? "";
        string output = text;

        if (secrets != null)
        {
            for (int i = 0; i < secrets.Length; i++)
            {
                string raw = secrets[i];
                if (string.IsNullOrWhiteSpace(raw)) continue;
                string trimmed = raw.Trim();
                if (trimmed.Length < 3) continue;
                output = output.Replace(trimmed, "[REDACTED]");
                if (trimmed.Length >= 6)
                {
                    try
                    {
                        string escaped = Uri.EscapeDataString(trimmed);
                        if (!string.IsNullOrEmpty(escaped) && escaped != trimmed)
                            output = output.Replace(escaped, "[REDACTED]");
                    }
                    catch (Exception) { }
                }
            }
        }

        output = AuthHeaderRegex.Replace(output, "$1[REDACTED]");
        output = BearerTokenRegex.Replace(output, "$1[REDACTED]");
        output = SkKeyRegex.Replace(output, "[REDACTED]");
        return output;
    }

    bool PersistedFileReadable()
    {
        try
        {
            if (string.IsNullOrEmpty(secretPath) || !File.Exists(secretPath) || !IsPlainPath(secretPath))
                return false;
            var info = new FileInfo(secretPath);
            return info.Length > 0 && info.Length <= 65536;
        }
        catch (Exception) { return false; }
    }

    string TryReadPersistedKeyLocked()
    {
        if (!PersistedFileReadable()) return "";
        byte[] cipher = null;
        byte[] plain = null;
        try
        {
            cipher = File.ReadAllBytes(secretPath);
            plain = ProtectedData.Unprotect(cipher, KeyEntropy, DataProtectionScope.CurrentUser);
            string key = Encoding.UTF8.GetString(plain).Trim();
            return key;
        }
        catch (Exception)
        {
            return "";
        }
        finally
        {
            if (plain != null) Array.Clear(plain, 0, plain.Length);
            if (cipher != null) Array.Clear(cipher, 0, cipher.Length);
        }
    }

    void DeletePersistedFileLocked()
    {
        if (string.IsNullOrEmpty(secretPath)) return;
        try
        {
            if (File.Exists(secretPath) && IsPlainPath(secretPath))
                File.Delete(secretPath);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    static void EnsurePlainDirectoryLocked(string dir)
    {
        if (Directory.Exists(dir))
        {
            if (!IsPlainPath(dir))
                throw new IOException("配置目录已重定向，已拒绝写入凭据。");
            return;
        }
        Directory.CreateDirectory(dir);
        if (!IsPlainPath(dir))
            throw new IOException("配置目录路径无效。");
    }

    static bool IsPlainPath(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0;
        }
        catch (Exception) { return false; }
    }

    static void DeleteFileQuietly(string path)
    {
        try
        {
            if (!string.IsNullOrEmpty(path) && File.Exists(path))
                File.Delete(path);
        }
        catch (Exception) { }
    }
}
