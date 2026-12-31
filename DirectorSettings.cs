using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

internal sealed class DirectorSettings
{
    public int Schema = 1;
    public bool Enabled = true;
    public bool OnboardingCompleted = false;    // false on fresh V3.1.x overwrite upgrade -> triggers 1-time optional guide
    public string Provider = "local";           // "local" | "remote" (default ALWAYS "local")
    public int IdleUnloadSeconds = 120;         // 0 = disabled; default 120s
    public string ModelsOrigin = "none";        // "none" | "external" | "app_owned"
    public string ModelsRoot = "";              // folder containing Qwen4\ or shard files
    public string RuntimeOrigin = "none";       // "none" | "external" | "app_owned"
    public string RuntimeRoot = "";             // folder containing cuda\ vulkan\ cpu\
    public string Backend = "auto";             // "auto" | "cuda" | "vulkan" | "cpu"
    public int Context = 16384;
    public int ChatLimit = 8192;
    public string KvMode = "默认";
    public bool RepairLora = true;
    public int GpuLayers = -1;
    public int Threads = 0;                     // 0 = auto

    // Non-sensitive Online API settings (API Key NEVER stored here!)
    public string OnlineBaseUrl = "";
    public string OnlineModel = "";
    public int OnlineTimeoutSeconds = 120;
    public bool OnlineRememberKey = false;
    public bool OnlineSendSeed = false;
    public bool OnlineDataScopeAccepted = false;
    public string ApprovedEndpoint = "";
    public bool TutorialSeen;
    public int OnlineContextLimit = 16384;

    // Default UI preferences (NO prompt text, NO history, NO locked text, NO confirmed draft!)
    public int DefaultMode = 2;
    public int DefaultPreset = 9;
    public string DefaultSystemLanguage = "中";
    public string DefaultOutputLanguage = "混";
    public int DefaultCreativity = 3;
    public int DefaultIntensity = 0;
    public int DefaultLengthLevel = 3;
    public string DefaultStyle = "自动";

    static readonly int[] ValidContexts = { 4096, 8192, 16384, 32768, 65536 };

    public static string FilePath(string configDir)
    {
        if (string.IsNullOrWhiteSpace(configDir)) return "";
        return Path.Combine(configDir, "director.json");
    }

    public DirectorSettings Clone()
    {
        var copy = new DirectorSettings
        {
            Schema = Schema,
            Enabled = Enabled,
            OnboardingCompleted = OnboardingCompleted,
            Provider = Provider,
            IdleUnloadSeconds = IdleUnloadSeconds,
            ModelsOrigin = ModelsOrigin,
            ModelsRoot = ModelsRoot,
            RuntimeOrigin = RuntimeOrigin,
            RuntimeRoot = RuntimeRoot,
            Backend = Backend,
            Context = Context,
            ChatLimit = ChatLimit,
            KvMode = KvMode,
            RepairLora = RepairLora,
            GpuLayers = GpuLayers,
            Threads = Threads,
            OnlineBaseUrl = OnlineBaseUrl,
            OnlineModel = OnlineModel,
            OnlineTimeoutSeconds = OnlineTimeoutSeconds,
            OnlineRememberKey = OnlineRememberKey,
            OnlineSendSeed = OnlineSendSeed,
            OnlineDataScopeAccepted = OnlineDataScopeAccepted,
            ApprovedEndpoint = ApprovedEndpoint,
            TutorialSeen = TutorialSeen,
            OnlineContextLimit = OnlineContextLimit,
            DefaultMode = DefaultMode,
            DefaultPreset = DefaultPreset,
            DefaultSystemLanguage = DefaultSystemLanguage,
            DefaultOutputLanguage = DefaultOutputLanguage,
            DefaultCreativity = DefaultCreativity,
            DefaultIntensity = DefaultIntensity,
            DefaultLengthLevel = DefaultLengthLevel,
            DefaultStyle = DefaultStyle
        };
        copy.Normalize();
        return copy;
    }

    void Normalize()
    {
        Schema = 1;
        string prov = (Provider ?? "local").Trim().ToLowerInvariant();
        Provider = (prov == "remote") ? "remote" : "local";

        if (IdleUnloadSeconds < 0) IdleUnloadSeconds = 120;
        if (IdleUnloadSeconds > 86400) IdleUnloadSeconds = 86400;

        ModelsOrigin = NormalizeOrigin(ModelsOrigin);
        ModelsRoot = (ModelsRoot ?? "").Trim();
        RuntimeOrigin = NormalizeOrigin(RuntimeOrigin);
        RuntimeRoot = (RuntimeRoot ?? "").Trim();

        string b = (Backend ?? "auto").Trim().ToLowerInvariant();
        Backend = (b == "cuda" || b == "vulkan" || b == "cpu") ? b : "auto";

        bool validCtx = false;
        for (int i = 0; i < ValidContexts.Length; i++)
        {
            if (ValidContexts[i] == Context) { validCtx = true; break; }
        }
        if (!validCtx) Context = 16384;

        if (ChatLimit < 32) ChatLimit = 32;
        if (ChatLimit > 32768) ChatLimit = 32768;

        string kv = (KvMode ?? "默认").Trim();
        if (string.Equals(kv, "Q8", StringComparison.OrdinalIgnoreCase)) KvMode = "Q8";
        else if (string.Equals(kv, "CPU", StringComparison.OrdinalIgnoreCase)) KvMode = "CPU";
        else KvMode = "默认";

        if (GpuLayers < -1) GpuLayers = -1;
        if (GpuLayers > 256) GpuLayers = 256;

        if (Threads < 0) Threads = 0;
        if (Threads > 64) Threads = 64;

        OnlineBaseUrl = (OnlineBaseUrl ?? "").Trim();
        string endpoint = RemoteOpenAiClient.Endpoint(OnlineBaseUrl);
        if (endpoint.Length == 0) OnlineBaseUrl = "";
        if (endpoint.Length == 0 || endpoint != ApprovedEndpoint)
        {
            OnlineDataScopeAccepted = false;
            ApprovedEndpoint = "";
        }
        OnlineModel = (OnlineModel ?? "").Trim();
        if (OnlineTimeoutSeconds < 5) OnlineTimeoutSeconds = 120;
        if (OnlineTimeoutSeconds > 600) OnlineTimeoutSeconds = 600;
        if (OnlineContextLimit < 1024) OnlineContextLimit = 16384;
        if (OnlineContextLimit > 262144) OnlineContextLimit = 262144;

        if (DefaultMode < 1 || DefaultMode > 5) DefaultMode = 2;
        if (DefaultPreset != 0 && DefaultPreset != 4 && DefaultPreset != 9) DefaultPreset = 9;
        DefaultSystemLanguage = (DefaultSystemLanguage == "英") ? "英" : "中";
        if (DefaultPreset == 4) DefaultSystemLanguage = "英";
        else if (DefaultPreset == 9) DefaultSystemLanguage = "中";

        if (DefaultOutputLanguage != "中" && DefaultOutputLanguage != "英"
            && DefaultOutputLanguage != "混" && DefaultOutputLanguage != "自动")
            DefaultOutputLanguage = "混";

        if (DefaultCreativity < 1 || DefaultCreativity > 4) DefaultCreativity = 3;
        if (DefaultIntensity < 0 || DefaultIntensity > 4) DefaultIntensity = 0;
        if (DefaultLengthLevel < 1 || DefaultLengthLevel > 4) DefaultLengthLevel = 3;
        DefaultStyle = string.IsNullOrWhiteSpace(DefaultStyle) ? "自动" : DefaultStyle.Trim();
    }

    static string NormalizeOrigin(string value)
    {
        string v = (value ?? "none").Trim().ToLowerInvariant();
        if (v == "external" || v == "app_owned") return v;
        return "none";
    }

    public static DirectorSettings Load(string configDir)
    {
        var defaults = new DirectorSettings();
        string path = FilePath(configDir);
        if (string.IsNullOrEmpty(path)) return defaults;

        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length == 0 || info.Length > 262144) return defaults;
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0) return defaults;

            string json = File.ReadAllText(path, Encoding.UTF8);
            var ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            var dict = ser.DeserializeObject(json) as Dictionary<string, object>;
            if (dict == null) return defaults;

            var s = new DirectorSettings();
            s.Schema = ReadInt(dict, "Schema", 1);
            s.Enabled = ReadBool(dict, "Enabled", true);
            bool hasOnboardingKey = dict.ContainsKey("OnboardingCompleted");
            s.OnboardingCompleted = ReadBool(dict, "OnboardingCompleted", false);
            s.Provider = ReadString(dict, "Provider", "local");
            s.IdleUnloadSeconds = ReadInt(dict, "IdleUnloadSeconds", 120);
            s.ModelsOrigin = ReadString(dict, "ModelsOrigin", "none");
            s.ModelsRoot = ReadString(dict, "ModelsRoot", "");
            s.RuntimeOrigin = ReadString(dict, "RuntimeOrigin", "none");
            s.RuntimeRoot = ReadString(dict, "RuntimeRoot", "");
            s.Backend = ReadString(dict, "Backend", "auto");
            s.Context = ReadInt(dict, "Context", 16384);
            s.ChatLimit = ReadInt(dict, "ChatLimit", 8192);
            s.KvMode = ReadString(dict, "KvMode", "默认");
            s.RepairLora = ReadBool(dict, "RepairLora", true);
            s.GpuLayers = ReadInt(dict, "GpuLayers", -1);
            s.Threads = ReadInt(dict, "Threads", 0);
            s.OnlineBaseUrl = ReadString(dict, "OnlineBaseUrl", "");
            s.OnlineModel = ReadString(dict, "OnlineModel", "");
            s.OnlineTimeoutSeconds = ReadInt(dict, "OnlineTimeoutSeconds", 120);
            s.OnlineRememberKey = ReadBool(dict, "OnlineRememberKey", false);
            s.OnlineSendSeed = ReadBool(dict, "OnlineSendSeed", false);
            s.OnlineDataScopeAccepted = ReadBool(dict, "OnlineDataScopeAccepted", false);
            s.ApprovedEndpoint = ReadString(dict,"ApprovedEndpoint","");
            s.TutorialSeen = ReadBool(dict,"TutorialSeen",hasOnboardingKey && s.OnboardingCompleted);
            s.OnlineContextLimit = ReadInt(dict, "OnlineContextLimit", 16384);
            s.DefaultMode = ReadInt(dict, "DefaultMode", 2);
            s.DefaultPreset = ReadInt(dict, "DefaultPreset", 9);
            s.DefaultSystemLanguage = ReadString(dict, "DefaultSystemLanguage", "中");
            s.DefaultOutputLanguage = ReadString(dict, "DefaultOutputLanguage", "混");
            s.DefaultCreativity = ReadInt(dict, "DefaultCreativity", 3);
            s.DefaultIntensity = ReadInt(dict, "DefaultIntensity", 0);
            s.DefaultLengthLevel = ReadInt(dict, "DefaultLengthLevel", 3);
            s.DefaultStyle = ReadString(dict, "DefaultStyle", "自动");
            s.Normalize();
            if (!hasOnboardingKey && (
                string.Equals(s.Provider, "remote", StringComparison.OrdinalIgnoreCase)
                || !string.Equals(s.ModelsOrigin, "none", StringComparison.OrdinalIgnoreCase)
                || !string.IsNullOrWhiteSpace(s.ModelsRoot)))
            {
                s.OnboardingCompleted = true;
            }
            return s;
        }
        catch (Exception)
        {
            return defaults;
        }
    }

    public static void Save(string configDir, DirectorSettings settings)
    {
        if (string.IsNullOrWhiteSpace(configDir))
            throw new ArgumentException("配置目录不能为空。", "configDir");
        if (settings == null)
            throw new ArgumentNullException("settings");

        DirectorSettings clean = settings.Clone();

        // Explicit whitelist dictionary: NEVER persists API keys, prompt text, history, drafts, or locked requirements.
        var payload = new Dictionary<string, object>();
        payload["Schema"] = clean.Schema;
        payload["Enabled"] = clean.Enabled;
        payload["OnboardingCompleted"] = clean.OnboardingCompleted;
        payload["Provider"] = clean.Provider;
        payload["IdleUnloadSeconds"] = clean.IdleUnloadSeconds;
        payload["ModelsOrigin"] = clean.ModelsOrigin;
        payload["ModelsRoot"] = clean.ModelsRoot;
        payload["RuntimeOrigin"] = clean.RuntimeOrigin;
        payload["RuntimeRoot"] = clean.RuntimeRoot;
        payload["Backend"] = clean.Backend;
        payload["Context"] = clean.Context;
        payload["ChatLimit"] = clean.ChatLimit;
        payload["KvMode"] = clean.KvMode;
        payload["RepairLora"] = clean.RepairLora;
        payload["GpuLayers"] = clean.GpuLayers;
        payload["Threads"] = clean.Threads;
        payload["OnlineBaseUrl"] = clean.OnlineBaseUrl;
        payload["OnlineModel"] = clean.OnlineModel;
        payload["OnlineTimeoutSeconds"] = clean.OnlineTimeoutSeconds;
        payload["OnlineRememberKey"] = clean.OnlineRememberKey;
        payload["OnlineSendSeed"] = clean.OnlineSendSeed;
        payload["OnlineDataScopeAccepted"] = clean.OnlineDataScopeAccepted;
        payload["ApprovedEndpoint"] = clean.ApprovedEndpoint;
        payload["TutorialSeen"] = clean.TutorialSeen;
        payload["OnlineContextLimit"] = clean.OnlineContextLimit;
        payload["DefaultMode"] = clean.DefaultMode;
        payload["DefaultPreset"] = clean.DefaultPreset;
        payload["DefaultSystemLanguage"] = clean.DefaultSystemLanguage;
        payload["DefaultOutputLanguage"] = clean.DefaultOutputLanguage;
        payload["DefaultCreativity"] = clean.DefaultCreativity;
        payload["DefaultIntensity"] = clean.DefaultIntensity;
        payload["DefaultLengthLevel"] = clean.DefaultLengthLevel;
        payload["DefaultStyle"] = clean.DefaultStyle;

        var ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        string json = ser.Serialize(payload);

        Directory.CreateDirectory(configDir);
        string target = FilePath(configDir);
        string tmp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var utf8NoBom = new UTF8Encoding(false);
        try
        {
            File.WriteAllText(tmp, json, utf8NoBom);
            if (File.Exists(target)) File.Replace(tmp, target, null);
            else File.Move(tmp, target);
            tmp = null;
        }
        finally
        {
            if (tmp != null)
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    static string ReadString(Dictionary<string, object> dict, string key, string fallback)
    {
        object val;
        if (!dict.TryGetValue(key, out val) || val == null) return fallback;
        return Convert.ToString(val, CultureInfo.InvariantCulture) ?? fallback;
    }

    static int ReadInt(Dictionary<string, object> dict, string key, int fallback)
    {
        object val;
        if (!dict.TryGetValue(key, out val) || val == null) return fallback;
        try
        {
            return Convert.ToInt32(val, CultureInfo.InvariantCulture);
        }
        catch (Exception)
        {
            return fallback;
        }
    }

    static bool ReadBool(Dictionary<string, object> dict, string key, bool fallback)
    {
        object val;
        if (!dict.TryGetValue(key, out val) || val == null) return fallback;
        try
        {
            return Convert.ToBoolean(val, CultureInfo.InvariantCulture);
        }
        catch (Exception)
        {
            return fallback;
        }
    }
}
