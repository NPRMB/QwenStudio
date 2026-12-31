using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

// Dedicated managed llama-server.exe supervisor with child-only Win32 Job Object
// (KILL_ON_JOB_CLOSE via STARTUPINFOEX), ephemeral --api-key-file, PID listener
// ownership check, secret-masked rotating log, and safe orphan session cleanup.
internal sealed class TextBackend : IDisposable
{
    public const string SessionOwnerPrefix = "QwenDesk llm session v1 ";
    public const string SessionMarkerFile = ".qwenllm-owner";

    const int LogLimit = 1024 * 1024;
    const int TailCapacity = 32768;
    const int MaxPortRetries = 4;
    const string KeyFileName = ".llama.key";
    const string TempSubdirName = "tmp";

    static readonly Encoding Utf8NoBom = new UTF8Encoding(false);
    static readonly object nvmlGate = new object();
    static bool nvmlAttempted;
    static bool nvmlAvailable;

    readonly string studioDataDir;
    readonly string logPath;
    readonly string sessionsDir;
    readonly int gpuIndex;
    readonly object gate = new object();
    readonly object tailGate = new object();
    readonly StringBuilder logTail = new StringBuilder(4096);

    IntPtr job;
    IntPtr process;
    int pid;
    int port;
    int lastExitCode;
    int effectiveContext;
    string apiKey = "";
    string activeBackendName = "";
    string effectiveKvMode = "";
    string currentSessionDir;
    FileStream sessionLease;
    Thread reader;
    bool disposed;

    public bool Running
    {
        get
        {
            lock (gate)
            {
                return process != IntPtr.Zero && WaitForSingleObject(process, 0) == 258;
            }
        }
    }

    public int Pid
    {
        get
        {
            lock (gate)
            {
                return Running ? pid : 0;
            }
        }
    }

    public int Port
    {
        get
        {
            lock (gate) { return port; }
        }
    }

    public int GpuIndex
    {
        get { return gpuIndex; }
    }

    public string BaseUrl
    {
        get
        {
            lock (gate)
            {
                return port > 0 ? "http://127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture) : "";
            }
        }
    }

    public string ApiKey
    {
        get
        {
            lock (gate) { return apiKey ?? ""; }
        }
    }

    public string ActiveBackendName
    {
        get
        {
            lock (gate) { return activeBackendName ?? ""; }
        }
    }

    public int EffectiveContext
    {
        get
        {
            lock (gate) { return effectiveContext; }
        }
    }

    public string EffectiveKvMode
    {
        get
        {
            lock (gate) { return effectiveKvMode ?? ""; }
        }
    }

    public string LogPath
    {
        get { return logPath; }
    }

    public int LastExitCode
    {
        get
        {
            lock (gate)
            {
                RefreshExitCodeLocked();
                return lastExitCode;
            }
        }
    }

    public bool OwnsListener
    {
        get
        {
            lock (gate)
            {
                if (!Running || port <= 0 || pid <= 0) return false;
                int bytes = 0;
                const int AF_INET = 2, TCP_TABLE_OWNER_PID_LISTENER = 3;
                GetExtendedTcpTable(IntPtr.Zero, ref bytes, false, AF_INET, TCP_TABLE_OWNER_PID_LISTENER, 0);
                if (bytes < 4) return false;
                IntPtr table = Marshal.AllocHGlobal(bytes);
                try
                {
                    if (GetExtendedTcpTable(table, ref bytes, false, AF_INET, TCP_TABLE_OWNER_PID_LISTENER, 0) != 0)
                        return false;
                    const int rowSize = 24;
                    int count = Math.Min(Marshal.ReadInt32(table), (bytes - 4) / rowSize);
                    for (int i = 0; i < count; i++)
                    {
                        IntPtr row = IntPtr.Add(table, 4 + rowSize * i);
                        int rowPort = (Marshal.ReadByte(row, 8) << 8) | Marshal.ReadByte(row, 9);
                        int address = Marshal.ReadInt32(row, 4);
                        if (rowPort == port && (address == 0x0100007f || address == 0) &&
                            Marshal.ReadInt32(row, 20) == pid)
                            return Running;
                    }
                    return false;
                }
                finally
                {
                    Marshal.FreeHGlobal(table);
                }
            }
        }
    }

    public TextBackend(string studioDataDir, int gpuIndex)
    {
        if (string.IsNullOrWhiteSpace(studioDataDir))
            throw new ArgumentException("studioDataDir 不能为空。", "studioDataDir");
        this.studioDataDir = Path.GetFullPath(studioDataDir);
        this.gpuIndex = gpuIndex < 0 ? 0 : gpuIndex;
        this.logPath = Path.Combine(this.studioDataDir, "runtime", "llama-server.log");
        this.sessionsDir = Path.Combine(this.studioDataDir, "runtime", "llm-sessions");
    }

    public void Start(string exePath, string shard1Path, string repairLoraPath, RuntimeOptions options, string backendName)
    {
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
            throw new DirectorTextException(TextBackendErrorKind.MissingFile, "未找到文本引擎程序：" + (exePath ?? ""));
        if (string.IsNullOrWhiteSpace(shard1Path) || !File.Exists(shard1Path))
            throw new DirectorTextException(TextBackendErrorKind.MissingFile, "未找到模型分片文件：" + (shard1Path ?? ""));

        RuntimeOptions opt = options != null ? options.Clone() : new RuntimeOptions();
        if (opt.RepairLora && !string.IsNullOrWhiteSpace(repairLoraPath) && !File.Exists(repairLoraPath))
            throw new DirectorTextException(TextBackendErrorKind.MissingFile, "未找到 Repair LoRA 文件：" + repairLoraPath);

        string normalizedBackend = string.IsNullOrWhiteSpace(backendName) ? "cpu" : backendName.Trim().ToLowerInvariant();
        string fullExe = Path.GetFullPath(exePath);
        string fullShard1 = Path.GetFullPath(shard1Path);
        string fullLora = (opt.RepairLora && !string.IsNullOrWhiteSpace(repairLoraPath)) ? Path.GetFullPath(repairLoraPath) : "";
        int ctx = opt.Context > 0 ? opt.Context : 16384;
        string kv = NormalizeKvMode(opt.KvMode);
        int threads = ResolveThreadCount(opt.Threads);

        lock (gate)
        {
            if (disposed) throw new ObjectDisposedException("TextBackend");
            StopLocked();
            SweepOrphanSessions(studioDataDir);
            Directory.CreateDirectory(Path.GetDirectoryName(logPath));

            Exception lastPortError = null;
            for (int attempt = 0; attempt < MaxPortRetries; attempt++)
            {
                ClearLogTail();
                int candidatePort = PickAvailablePort();
                string key = GenerateApiKeyHex();
                string tempDir;
                string keyFilePath;

                try
                {
                    BeginSessionLocked(key, out tempDir, out keyFilePath);
                    job = CreateJobObject(IntPtr.Zero, null);
                    Check(job != IntPtr.Zero);
                    var limits = new ExtendedLimits();
                    limits.Basic.Flags = 0x2000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
                    Check(SetInformationJobObject(job, 9, ref limits, Marshal.SizeOf(typeof(ExtendedLimits))));

                    port = candidatePort;
                    apiKey = key;
                    activeBackendName = normalizedBackend;
                    effectiveContext = ctx;
                    effectiveKvMode = kv;
                    lastExitCode = 0;

                    StringBuilder cmd = BuildCommandLine(fullExe, fullShard1, fullLora, candidatePort, keyFilePath, ctx, kv, threads, opt.GpuLayers, normalizedBackend);
                    LaunchLocked(fullExe, cmd, tempDir, key);

                    // Brief check for immediate bind race so Start() retries another loopback port cleanly.
                    if (WaitForSingleObject(process, 120) != 258)
                    {
                        RefreshExitCodeLocked();
                        if (reader != null && reader.IsAlive) reader.Join(250);
                        string tail = ReadRecentLogTail(2048);
                        if (ClassifyLaunchFailure(lastExitCode, tail) == TextBackendErrorKind.PortConflict && attempt + 1 < MaxPortRetries)
                        {
                            lastPortError = new DirectorTextException(TextBackendErrorKind.PortConflict, "本地推理端口冲突，正在重选端口。");
                            StopLocked();
                            continue;
                        }
                    }
                    return;
                }
                catch (Exception ex)
                {
                    StopLocked();
                    if (ex is DirectorTextException && ((DirectorTextException)ex).Kind == TextBackendErrorKind.PortConflict && attempt + 1 < MaxPortRetries)
                    {
                        lastPortError = ex;
                        continue;
                    }
                    throw;
                }
            }

            if (lastPortError != null) throw lastPortError;
            throw new DirectorTextException(TextBackendErrorKind.PortConflict, "连续尝试多个本地回环端口均发生冲突，请稍后重试。");
        }
    }

    public void Stop()
    {
        lock (gate)
        {
            StopLocked();
        }
    }

    public double ReadProcessPeakGiB()
    {
        lock (gate)
        {
            if (process == IntPtr.Zero) return 0.0;
            try
            {
                var counters = new ProcessMemoryCounters();
                uint cb = (uint)Marshal.SizeOf(typeof(ProcessMemoryCounters));
                counters.cb = cb;
                if (GetProcessMemoryInfo(process, out counters, cb))
                    return counters.PeakWorkingSetSize.ToUInt64() / 1073741824.0;
            }
            catch (Exception) { }
            return 0.0;
        }
    }

    public static double ReadGpuUsedGiB(int gpuIndex)
    {
        if (gpuIndex < 0) gpuIndex = 0;
        lock (nvmlGate)
        {
            if (!nvmlAttempted)
            {
                nvmlAttempted = true;
                try
                {
                    nvmlAvailable = nvmlInit_v2() == 0;
                }
                catch (Exception)
                {
                    nvmlAvailable = false;
                }
            }
            if (!nvmlAvailable) return 0.0;
            try
            {
                IntPtr dev;
                if (nvmlDeviceGetHandleByIndex_v2((uint)gpuIndex, out dev) != 0) return 0.0;
                NvmlMemory mem;
                if (nvmlDeviceGetMemoryInfo(dev, out mem) != 0) return 0.0;
                return mem.Used / 1073741824.0;
            }
            catch (Exception)
            {
                return 0.0;
            }
        }
    }

    public string ReadRecentLogTail(int maxChars)
    {
        if (maxChars <= 0) return "";
        string raw;
        lock (tailGate)
        {
            if (logTail.Length == 0) raw = "";
            else if (logTail.Length <= maxChars) raw = logTail.ToString();
            else raw = logTail.ToString(logTail.Length - maxChars, maxChars);
        }
        return SecretStore.Mask(raw, ApiKey);
    }

    public static int PickFreeLoopbackPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        try
        {
            listener.Start();
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        finally
        {
            listener.Stop();
        }
    }

    public static int ResolveThreadCount(int configuredThreads)
    {
        if (configuredThreads > 0) return configuredThreads;
        int half = Environment.ProcessorCount / 2;
        if (half < 2) return 2;
        if (half > 8) return 8;
        return half;
    }

    public static TextBackendErrorKind ClassifyLaunchFailure(int exitCode, string logTail)
    {
        // Windows loader / DLL errors frequently terminate before writing stderr.
        if (exitCode == -1073741515 || // 0xC0000135 STATUS_DLL_NOT_FOUND
            exitCode == -1073741511 || // 0xC0000139 STATUS_ENTRYPOINT_NOT_FOUND
            exitCode == -1073741701 || // 0xC000007B STATUS_INVALID_IMAGE_FORMAT
            exitCode == -1073741502)   // 0xC0000142 STATUS_DLL_INIT_FAILED
            return TextBackendErrorKind.MissingDll;

        if (exitCode == -1073741795)   // 0xC000001D STATUS_ILLEGAL_INSTRUCTION
            return TextBackendErrorKind.UnsupportedArch;

        string low = (logTail ?? "").ToLowerInvariant();

        if (ContainsAny(low,
            "address already in use",
            "failed to bind",
            "couldn't bind",
            "could not bind",
            "cannot bind",
            "bind failed",
            "port already",
            "wsaeaddrinuse",
            "error 10048"))
            return TextBackendErrorKind.PortConflict;

        if (ContainsAny(low,
            "out of memory",
            "cudamalloc failed",
            "failed to allocate",
            "unable to allocate",
            "not enough memory",
            "insufficient memory",
            "vk_error_out_of_device_memory",
            "vk_error_out_of_host_memory",
            "bad_alloc",
            "cannot fit",
            "failed to fit",
            "kv cache",
            "oom"))
            return TextBackendErrorKind.OutOfMemory;

        if (ContainsAny(low,
            "no such file",
            "file not found",
            "cannot open",
            "failed to open",
            "does not exist",
            "the system cannot find the file"))
            return TextBackendErrorKind.MissingFile;

        if (ContainsAny(low,
            "invalid magic",
            "bad magic",
            "corrupt",
            "truncated",
            "unexpected eof",
            "not a gguf",
            "invalid gguf",
            "gguf_init_from_file",
            "invalid tensor",
            "checksum",
            "hash mismatch",
            "failed to load model"))
            return TextBackendErrorKind.CorruptFile;

        if (ContainsAny(low,
            "unknown model architecture",
            "unsupported architecture",
            "unsupported model",
            "unknown tensor type",
            "unsupported gguf",
            "unsupported version",
            "illegal instruction",
            "compute capability"))
            return TextBackendErrorKind.UnsupportedArch;

        if (ContainsAny(low,
            ".dll",
            "dll not found",
            "driver version is insufficient",
            "no cuda-capable device",
            "failed to initialize cuda",
            "vulkan initialization failed",
            "no vulkan devices",
            "vk_error_initialization_failed",
            "failed to load backend",
            "cannot load library"))
            return TextBackendErrorKind.MissingDll;

        return TextBackendErrorKind.Unknown;
    }

    public static void SweepOrphanSessions(string studioDataDir)
    {
        if (string.IsNullOrWhiteSpace(studioDataDir)) return;
        try
        {
            string sessions = Path.GetFullPath(Path.Combine(studioDataDir, "runtime", "llm-sessions"));
            VerifyNoReparseChain(sessions);
            if (!Directory.Exists(sessions)) return;
            foreach (string folder in Directory.GetDirectories(sessions))
                RetireSessionFolder(sessions, folder);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            StopLocked();
        }
    }

    void StopLocked()
    {
        RefreshExitCodeLocked();
        if (job != IntPtr.Zero)
        {
            CloseHandle(job);
            job = IntPtr.Zero;
        }
        if (process != IntPtr.Zero)
        {
            WaitForSingleObject(process, 3000);
            RefreshExitCodeLocked();
            CloseHandle(process);
            process = IntPtr.Zero;
            pid = 0;
        }
        if (reader != null && reader.IsAlive)
            reader.Join(500);
        reader = null;

        port = 0;
        apiKey = "";
        effectiveContext = 0;
        activeBackendName = "";
        effectiveKvMode = "";

        EndSessionLocked();
    }

    void RefreshExitCodeLocked()
    {
        if (process == IntPtr.Zero) return;
        if (WaitForSingleObject(process, 0) == 258) return;
        uint code;
        if (GetExitCodeProcess(process, out code))
            lastExitCode = unchecked((int)code);
    }

    int PickAvailablePort()
    {
        for (int i = 0; i < 8; i++)
        {
            int p = PickFreeLoopbackPort();
            if (!IsLoopbackPortBusy(p)) return p;
        }
        return PickFreeLoopbackPort();
    }

    static bool IsLoopbackPortBusy(int port)
    {
        try
        {
            foreach (IPEndPoint ep in IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners())
            {
                if (ep.Port == port && (IPAddress.IsLoopback(ep.Address) || ep.Address.Equals(IPAddress.Any)))
                    return true;
            }
        }
        catch (Exception) { }
        return false;
    }

    static string NormalizeKvMode(string kvMode)
    {
        if (string.Equals(kvMode, "Q8", StringComparison.OrdinalIgnoreCase)) return "Q8";
        if (string.Equals(kvMode, "CPU", StringComparison.OrdinalIgnoreCase)) return "CPU";
        return "默认";
    }

    static string GenerateApiKeyHex()
    {
        byte[] bytes = new byte[16];
        using (var rng = new RNGCryptoServiceProvider())
            rng.GetBytes(bytes);
        var sb = new StringBuilder(32);
        for (int i = 0; i < bytes.Length; i++)
            sb.Append(bytes[i].ToString("x2", CultureInfo.InvariantCulture));
        return sb.ToString();
    }

    static StringBuilder BuildCommandLine(
        string exePath, string shard1Path, string repairLoraPath,
        int port, string keyFilePath, int ctx, string kvMode,
        int threads, int gpuLayers, string backendName)
    {
        var cmd = new StringBuilder(512);
        cmd.Append(QuoteArg(exePath));
        cmd.Append(" -m ").Append(QuoteArg(shard1Path));
        cmd.Append(" --host 127.0.0.1");
        cmd.Append(" --port ").Append(port.ToString(CultureInfo.InvariantCulture));
        cmd.Append(" --api-key-file ").Append(QuoteArg(keyFilePath));
        cmd.Append(" --no-webui --no-warmup -np 1");
        cmd.Append(" -c ").Append(ctx.ToString(CultureInfo.InvariantCulture));
        cmd.Append(" -b 256 -ub 128");
        cmd.Append(" -t ").Append(threads.ToString(CultureInfo.InvariantCulture));
        cmd.Append(" -tb ").Append(threads.ToString(CultureInfo.InvariantCulture));
        cmd.Append(" --cache-ram 0 --reasoning off --jinja");

        if (string.Equals(kvMode, "Q8", StringComparison.OrdinalIgnoreCase))
            cmd.Append(" -ctk q8_0 -ctv q8_0 -fa on");
        else if (string.Equals(kvMode, "CPU", StringComparison.OrdinalIgnoreCase))
            cmd.Append(" --no-kv-offload");

        if (string.Equals(backendName, "cpu", StringComparison.OrdinalIgnoreCase))
            cmd.Append(" -ngl 0");
        else if (gpuLayers >= 0)
            cmd.Append(" -ngl ").Append(gpuLayers.ToString(CultureInfo.InvariantCulture)).Append(" --fit off");
        else
            cmd.Append(" --fit on --fit-target 1350");

        if (!string.IsNullOrEmpty(repairLoraPath))
            cmd.Append(" --lora ").Append(QuoteArg(repairLoraPath));

        return cmd;
    }

    static string QuoteArg(string value)
    {
        if (string.IsNullOrEmpty(value)) return "\"\"";
        return "\"" + value.Replace("\"", "\\\"") + "\"";
    }

    void BeginSessionLocked(string key, out string tempDir, out string keyFilePath)
    {
        VerifyNoReparseChain(sessionsDir);
        Directory.CreateDirectory(sessionsDir);
        string id = Guid.NewGuid().ToString("N");
        currentSessionDir = Path.Combine(sessionsDir, id);
        Directory.CreateDirectory(currentSessionDir);
        if (!PlainPath(currentSessionDir))
            throw new IOException("无效的文本引擎临时会话目录。");

        string markerPath = Path.Combine(currentSessionDir, SessionMarkerFile);
        sessionLease = new FileStream(markerPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        byte[] stamp = Encoding.ASCII.GetBytes(SessionOwnerPrefix + id);
        sessionLease.Write(stamp, 0, stamp.Length);
        sessionLease.Flush(true);

        tempDir = Path.Combine(currentSessionDir, TempSubdirName);
        Directory.CreateDirectory(tempDir);

        keyFilePath = Path.Combine(currentSessionDir, KeyFileName);
        File.WriteAllText(keyFilePath, key + "\n", Utf8NoBom);
    }

    void EndSessionLocked()
    {
        if (sessionLease != null)
        {
            try { sessionLease.Dispose(); }
            catch (Exception) { }
            sessionLease = null;
        }
        if (currentSessionDir == null) return;
        string folder = currentSessionDir;
        currentSessionDir = null;
        try
        {
            VerifyNoReparseChain(sessionsDir);
            RetireSessionFolder(sessionsDir, folder);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    static void VerifyNoReparseChain(string path)
    {
        var folder = new DirectoryInfo(path);
        for (int level = 0; level < 4 && folder != null; level++, folder = folder.Parent)
        {
            if (folder.Exists && !PlainPath(folder.FullName))
                throw new IOException("文本引擎临时目录已重定向，已跳过清理。");
        }
    }

    static bool PlainPath(string path)
    {
        return (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0;
    }

    static void PrunePlainDirectory(string path)
    {
        if (!Directory.Exists(path) || !PlainPath(path)) return;
        foreach (string file in Directory.GetFiles(path))
            if (PlainPath(file)) File.Delete(file);
        foreach (string sub in Directory.GetDirectories(path))
            PrunePlainDirectory(sub);
        Directory.Delete(path, false);
    }

    static void RetireSessionFolder(string sessionsRoot, string folder)
    {
        try
        {
            string id = Path.GetFileName(folder);
            Guid parsed;
            if (!Guid.TryParseExact(id, "N", out parsed) ||
                !string.Equals(Path.GetDirectoryName(Path.GetFullPath(folder)), sessionsRoot, StringComparison.OrdinalIgnoreCase) ||
                !PlainPath(folder))
                return;

            string marker = Path.Combine(folder, SessionMarkerFile);
            if (!File.Exists(marker) || !PlainPath(marker)) return;

            using (var stream = new FileStream(marker, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                string expected = SessionOwnerPrefix + id;
                if (stream.Length != expected.Length) return;
                using (var sr = new StreamReader(stream, Encoding.ASCII))
                {
                    if (!string.Equals(sr.ReadToEnd(), expected, StringComparison.Ordinal))
                        return;
                    string keyFile = Path.Combine(folder, KeyFileName);
                    if (File.Exists(keyFile) && PlainPath(keyFile)) File.Delete(keyFile);
                    PrunePlainDirectory(Path.Combine(folder, TempSubdirName));
                    if (Directory.GetFileSystemEntries(folder).Length != 1) return;
                }
            }
            File.Delete(marker);
            Directory.Delete(folder, false);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    void LaunchLocked(string exePath, StringBuilder cmd, string tempDir, string secretKey)
    {
        var sa = new SecurityAttributes { Length = Marshal.SizeOf(typeof(SecurityAttributes)), InheritHandle = 1 };
        SafeFileHandle read, write;
        Check(CreatePipe(out read, out write, ref sa, 0));
        try
        {
            using (write)
            using (var input = CreateFile("NUL", 0x80000000, 3, ref sa, 3, 0, IntPtr.Zero))
            {
                Check(!input.IsInvalid);
                var si = new StartupInfoEx();
                si.cb = Marshal.SizeOf(typeof(StartupInfoEx));
                si.Flags = 0x101; // STARTF_USESTDHANDLES | STARTF_USESHOWWINDOW (SW_HIDE = 0)
                si.StdInput = input.DangerousGetHandle();
                si.StdError = si.StdOutput = write.DangerousGetHandle();

                IntPtr size = IntPtr.Zero;
                InitializeProcThreadAttributeList(IntPtr.Zero, 2, 0, ref size);
                Check(size != IntPtr.Zero);
                IntPtr attributes = Marshal.AllocHGlobal(size);
                IntPtr handles = Marshal.AllocHGlobal(3 * IntPtr.Size);
                IntPtr env = IntPtr.Zero;
                try
                {
                    Check(InitializeProcThreadAttributeList(attributes, 2, 0, ref size));
                    si.Attributes = attributes;
                    Marshal.WriteIntPtr(handles, 0, si.StdInput);
                    Marshal.WriteIntPtr(handles, IntPtr.Size, si.StdOutput);
                    IntPtr jobSlot = IntPtr.Add(handles, 2 * IntPtr.Size);
                    Marshal.WriteIntPtr(jobSlot, job);
                    // Only pass IO handles to child; attach ONLY child to job atomically.
                    AddAttribute(attributes, 0x20002, handles, 2);
                    AddAttribute(attributes, 0x2000D, jobSlot, 1);

                    env = BuildChildEnvironment(tempDir);
                    string workingDir = Path.GetDirectoryName(exePath);
                    const uint CREATE_NO_WINDOW = 0x08000000;
                    const uint EXTENDED_STARTUPINFO_PRESENT = 0x00080000;
                    const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;

                    ProcessInfo child;
                    Check(CreateProcess(exePath, cmd, IntPtr.Zero, IntPtr.Zero, true,
                        CREATE_NO_WINDOW | EXTENDED_STARTUPINFO_PRESENT | CREATE_UNICODE_ENVIRONMENT,
                        env, workingDir, ref si, out child));
                    process = child.Process;
                    pid = child.Pid;
                    CloseHandle(child.Thread);
                }
                finally
                {
                    if (si.Attributes != IntPtr.Zero) DeleteProcThreadAttributeList(attributes);
                    Marshal.FreeHGlobal(attributes);
                    Marshal.FreeHGlobal(handles);
                    if (env != IntPtr.Zero) Marshal.FreeHGlobal(env);
                }
            }

            SafeFileHandle pipe = read;
            string backendLabel = activeBackendName;
            int ctxLabel = effectiveContext;
            string kvLabel = effectiveKvMode;
            reader = new Thread(new ThreadStart(delegate
            {
                DrainPipe(pipe, secretKey, backendLabel, ctxLabel, kvLabel);
            })) { IsBackground = true };
            reader.Start();
        }
        catch
        {
            read.Dispose();
            throw;
        }
    }

    IntPtr BuildChildEnvironment(string tempDir)
    {
        var vars = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            string k = (string)entry.Key;
            if (k.StartsWith("LLAMA_ARG_", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(k, "LLAMA_API_KEY", StringComparison.OrdinalIgnoreCase))
                continue;
            vars[k] = (string)entry.Value;
        }

        string mask;
        if (vars.TryGetValue("CUDA_VISIBLE_DEVICES", out mask) && !string.IsNullOrWhiteSpace(mask))
        {
            string[] devices = mask.Split(',');
            if (gpuIndex >= 0 && gpuIndex < devices.Length)
                vars["CUDA_VISIBLE_DEVICES"] = devices[gpuIndex].Trim();
            else
                vars["CUDA_VISIBLE_DEVICES"] = gpuIndex.ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            vars["CUDA_VISIBLE_DEVICES"] = gpuIndex.ToString(CultureInfo.InvariantCulture);
        }

        vars["TEMP"] = tempDir;
        vars["TMP"] = tempDir;
        vars["TMPDIR"] = tempDir;

        var sb = new StringBuilder();
        foreach (var pair in vars)
            sb.Append(pair.Key).Append('=').Append(pair.Value).Append('\0');
        sb.Append('\0');
        return Marshal.StringToHGlobalUni(sb.ToString());
    }

    void DrainPipe(SafeFileHandle pipe, string secretKey, string backendLabel, int ctxLabel, string kvLabel)
    {
        try
        {
            using (pipe)
            using (var stream = new FileStream(pipe, FileAccess.Read, 4096, false))
            {
                string header = "\r\n--- llama-server (" + backendLabel + ", ctx=" +
                    ctxLabel.ToString(CultureInfo.InvariantCulture) + ", kv=" + kvLabel + ") " +
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " ---\r\n";
                AppendLogBytes(Utf8NoBom.GetBytes(header));

                Decoder decoder = Encoding.UTF8.GetDecoder();
                byte[] buffer = new byte[4096];
                char[] chars = new char[8192];
                int n;
                while ((n = stream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    int charCount = decoder.GetCharCount(buffer, 0, n, false);
                    if (charCount > chars.Length) chars = new char[charCount];
                    int produced = decoder.GetChars(buffer, 0, n, chars, 0, false);
                    if (produced > 0)
                    {
                        string text = new string(chars, 0, produced);
                        string masked = SecretStore.Mask(text, secretKey);
                        AppendLogTail(masked);
                        AppendLogBytes(Utf8NoBom.GetBytes(masked));
                    }
                }
            }
        }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
    }

    void ClearLogTail()
    {
        lock (tailGate) { logTail.Length = 0; }
    }

    void AppendLogTail(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        lock (tailGate)
        {
            logTail.Append(text);
            if (logTail.Length > TailCapacity)
                logTail.Remove(0, logTail.Length - TailCapacity);
        }
    }

    void AppendLogBytes(byte[] bytes)
    {
        if (bytes == null || bytes.Length == 0) return;
        try
        {
            var info = new FileInfo(logPath);
            if (info.Exists && info.Length + bytes.Length > LogLimit)
            {
                string previous = logPath + ".1";
                if (File.Exists(previous)) File.Replace(logPath, previous, null);
                else File.Move(logPath, previous);
            }
            using (var file = new FileStream(logPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                file.Write(bytes, 0, bytes.Length);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    static bool ContainsAny(string haystack, params string[] needles)
    {
        for (int i = 0; i < needles.Length; i++)
        {
            if (haystack.IndexOf(needles[i], StringComparison.Ordinal) >= 0)
                return true;
        }
        return false;
    }

    static void AddAttribute(IntPtr attrs, int key, IntPtr values, int length)
    {
        Check(UpdateProcThreadAttribute(attrs, 0, new IntPtr(key), values,
            new IntPtr(length * IntPtr.Size), IntPtr.Zero, IntPtr.Zero));
    }

    static void Check(bool ok)
    {
        if (!ok) throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    [StructLayout(LayoutKind.Sequential)]
    struct SecurityAttributes { public int Length; public IntPtr Descriptor; public int InheritHandle; }

    [StructLayout(LayoutKind.Sequential)]
    struct BasicLimits
    {
        public long UserTime, JobTime;
        public uint Flags;
        public UIntPtr MinWorkingSet, MaxWorkingSet;
        public uint ActiveProcesses;
        public UIntPtr Affinity;
        public uint Priority, Scheduling;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ExtendedLimits
    {
        public BasicLimits Basic;
        public ulong ReadCount, WriteCount, OtherCount, ReadBytes, WriteBytes, OtherBytes;
        public UIntPtr ProcessMemory, JobMemory, PeakProcess, PeakJob;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct StartupInfoEx
    {
        public int cb;
        public IntPtr Reserved, Desktop, Title;
        public int X, Y, Width, Height, XChars, YChars, Fill, Flags;
        public short Show, ReservedBytes;
        public IntPtr Reserved2, StdInput, StdOutput, StdError, Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ProcessInfo { public IntPtr Process, Thread; public int Pid, Tid; }

    [StructLayout(LayoutKind.Sequential)]
    struct ProcessMemoryCounters
    {
        public uint cb;
        public uint PageFaultCount;
        public UIntPtr PeakWorkingSetSize;
        public UIntPtr WorkingSetSize;
        public UIntPtr QuotaPeakPagedPoolUsage;
        public UIntPtr QuotaPagedPoolUsage;
        public UIntPtr QuotaPeakNonPagedPoolUsage;
        public UIntPtr QuotaNonPagedPoolUsage;
        public UIntPtr PagefileUsage;
        public UIntPtr PeakPagefileUsage;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct NvmlMemory
    {
        public ulong Total;
        public ulong Free;
        public ulong Used;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr CreateJobObject(IntPtr security, string name);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetInformationJobObject(IntPtr job, int type, ref ExtendedLimits limits, int cb);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CreatePipe(out SafeFileHandle read, out SafeFileHandle write, ref SecurityAttributes sa, int size);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern SafeFileHandle CreateFile(string path, uint access, int share, ref SecurityAttributes sa, int mode, int flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool UpdateProcThreadAttribute(IntPtr list, int flags, IntPtr attribute, IntPtr value, IntPtr bytes, IntPtr previous, IntPtr returned);
    [DllImport("kernel32.dll")]
    static extern void DeleteProcThreadAttributeList(IntPtr list);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CreateProcess(string app, StringBuilder command, IntPtr processSA, IntPtr threadSA, bool inherit,
        uint flags, IntPtr env, string cwd, ref StartupInfoEx startup, out ProcessInfo info);
    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll")]
    static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetExitCodeProcess(IntPtr handle, out uint exitCode);
    [DllImport("iphlpapi.dll")]
    static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int family, int kind, int reserved);
    [DllImport("psapi.dll", SetLastError = true)]
    static extern bool GetProcessMemoryInfo(IntPtr hProcess, out ProcessMemoryCounters counters, uint cb);
    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    static extern int nvmlInit_v2();
    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    static extern int nvmlDeviceGetMemoryInfo(IntPtr device, out NvmlMemory memory);
}
