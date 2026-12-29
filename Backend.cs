using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

// The launcher owns a private Windows job. It never looks up a process by name
// to stop it. A server that was already listening is never added to the job.
internal sealed class Backend : IDisposable
{
    public static readonly int Port = PickPort();
    static int PickPort()
    {
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback,0);
        try { listener.Start(); return ((System.Net.IPEndPoint)listener.LocalEndpoint).Port; }
        finally { listener.Stop(); }
    }
    const int LogLimit = 1024 * 1024;
    readonly string root, logPath;
    readonly SessionStorage storage;
    readonly object gate = new object();
    IntPtr job, process;
    int pid;
    Thread reader;
    bool disposed;

    public Backend(string root, string logPath)
    {
        this.root = Path.GetFullPath(root);
        this.logPath = Path.GetFullPath(logPath);
        storage = new SessionStorage(this.root);
        storage.Sweep();
    }

    public bool Running
    {
        get { lock (gate) return process != IntPtr.Zero && WaitForSingleObject(process, 0) == 258; }
    }

    public int Pid { get { lock (gate) return Running ? pid : 0; } }

    public static bool PortBusy
    {
        get
        {
            foreach (var ep in IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners())
                if (ep.Port == Port) return true;
            return false;
        }
    }

    public bool OwnsListener
    {
        get
        {
            lock (gate)
            {
                if (!Running) return false;
                int bytes = 0;
                const int AF_INET = 2, TCP_TABLE_OWNER_PID_LISTENER = 3;
                GetExtendedTcpTable(IntPtr.Zero, ref bytes, false, AF_INET, TCP_TABLE_OWNER_PID_LISTENER, 0);
                if (bytes < 4) return false;
                IntPtr table = Marshal.AllocHGlobal(bytes);
                try
                {
                    if (GetExtendedTcpTable(table, ref bytes, false, AF_INET, TCP_TABLE_OWNER_PID_LISTENER, 0) != 0)
                        return false;
                    // MIB_TCPROW_OWNER_PID stores IP and port in network byte order.
                    const int rowSize = 24;
                    int count = Math.Min(Marshal.ReadInt32(table), (bytes - 4) / rowSize);
                    for (int i = 0; i < count; i++)
                    {
                        IntPtr row = IntPtr.Add(table, 4 + rowSize * i);
                        int port = (Marshal.ReadByte(row, 8) << 8) | Marshal.ReadByte(row, 9);
                        int address = Marshal.ReadInt32(row, 4);
                        if (port == Port && (address == 0x0100007f || address == 0) &&
                            Marshal.ReadInt32(row, 20) == pid) return Running;
                    }
                    return false;
                }
                finally { Marshal.FreeHGlobal(table); }
            }
        }
    }

    public void Start()
    {
        lock (gate)
        {
            if (disposed) throw new ObjectDisposedException("Backend");
            if (Running) return;
            Stop();
            if (PortBusy) throw new InvalidOperationException("专用端口已被占用，请重新启动画室。");
            string python = Path.Combine(root, @"python_embeded\python.exe");
            if (!File.Exists(python) || !File.Exists(Path.Combine(root, @"ComfyUI\main.py")))
                throw new FileNotFoundException("找不到 ComfyUI 或内置 Python，请检查安装目录。", root);
            Directory.CreateDirectory(Path.GetDirectoryName(logPath));
            try
            {
                storage.Begin();
                job = CreateJobObject(IntPtr.Zero, null);
                Check(job != IntPtr.Zero);
                var limits = new ExtendedLimits();
                limits.Basic.Flags = 0x2000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
                Check(SetInformationJobObject(job, 9, ref limits, Marshal.SizeOf(typeof(ExtendedLimits))));
                Launch(python);
            }
            catch { Stop(); throw; }
        }
    }

    // STARTUPINFOEX puts Python in the job atomically at creation. Even a
    // launcher crash during startup cannot leave an untracked server behind.
    void Launch(string python)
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
                si.Flags = 0x101; // STARTF_USESTDHANDLES | STARTF_USESHOWWINDOW, SW_HIDE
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
                    // Only pass the two IO handles to the child. Never inherit a job handle.
                    AddAttribute(attributes, 0x20002, handles, 2);
                    AddAttribute(attributes, 0x2000D, jobSlot, 1);
                    env = ChildEnvironment();
                    // Embedded Python ignores PYTHONDONTWRITEBYTECODE. -B still
                    // permits reading existing bytecode. The desktop panel uses
                    // the queue and file APIs, not the asset catalog.
                    var plan=StudioSetup.Active;
                    var cmd = new StringBuilder("\"" + python + "\" -s -B \""+Path.Combine(root,@"ComfyUI\main.py")+"\" --windows-standalone-build --disable-auto-launch --preview-method none --offline --disable-all-custom-nodes")
                        .Append(" --listen 127.0.0.1 --port ").Append(Port)
                        .Append(StudioSetup.FastDisk?" --fast-disk":"")
                        .Append(" --cache-ram ").Append(StudioSetup.CacheArgs)
                        .Append(StudioSetup.MainModel.EndsWith(".gguf",StringComparison.OrdinalIgnoreCase)?" --whitelist-custom-nodes ComfyUI-GGUF":"")
                        .Append(" --disable-assets --temp-directory \"").Append(storage.ComfyBase).Append("\"");
                    if(plan.Shared)cmd.Append(Deploy.SharedArgs(plan,storage.PythonTemp));
                    const uint CREATE_NO_WINDOW = 0x08000000, EXTENDED_STARTUPINFO_PRESENT = 0x00080000,
                               CREATE_UNICODE_ENVIRONMENT = 0x400;
                    ProcessInfo child;
                    Check(CreateProcess(python, cmd, IntPtr.Zero, IntPtr.Zero, true,
                        CREATE_NO_WINDOW | EXTENDED_STARTUPINFO_PRESENT | CREATE_UNICODE_ENVIRONMENT,
                        env, plan.Shared?plan.Work:root, ref si, out child));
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
            var pipe = read;
            reader = new Thread(new ThreadStart(delegate { Drain(pipe); })) { IsBackground = true };
            reader.Start();
        }
        catch { read.Dispose(); throw; }
    }

    static void AddAttribute(IntPtr attrs, int key, IntPtr values, int length)
    {
        Check(UpdateProcThreadAttribute(attrs, 0, new IntPtr(key), values,
            new IntPtr(length * IntPtr.Size), IntPtr.Zero, IntPtr.Zero));
    }

    IntPtr ChildEnvironment()
    {
        var vars = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
            vars[(string)entry.Key] = (string)entry.Value;
        int selected=StudioSetup.Active.Hardware.GpuIndex;
        string mask;
        if(vars.TryGetValue("CUDA_VISIBLE_DEVICES",out mask) && !String.IsNullOrWhiteSpace(mask)){
            string[] devices=mask.Split(',');
            if(selected>=devices.Length) throw new InvalidOperationException("显卡可见性已变更，请重新检测。");
            vars["CUDA_VISIBLE_DEVICES"]=devices[selected].Trim();
        }else vars["CUDA_VISIBLE_DEVICES"]=selected.ToString();
        vars["PYTHONIOENCODING"] = "utf-8";
        vars["PYTHONUNBUFFERED"] = "1";
        // Only the private child inherits these paths. Leave the user's
        // model downloads, Python packages and external ComfyUI untouched.
        string temp = storage.PythonTemp;
        vars["TEMP"] = vars["TMP"] = vars["TMPDIR"] = temp;
        if(StudioSetup.Active.Shared){
                vars["HF_HOME"]=Path.Combine(temp,"hf");
                vars["TORCH_HOME"]=Path.Combine(temp,"torch");
                vars["HF_HUB_OFFLINE"]="1";
                vars["XDG_CACHE_HOME"]=Path.Combine(temp,"cache");
            }
            vars["PYTHONDONTWRITEBYTECODE"] = "1";
        vars["TORCHINDUCTOR_CACHE_DIR"] = Path.Combine(temp,"inductor");
        vars["TRITON_CACHE_DIR"] = Path.Combine(temp,"triton");
        var s = new StringBuilder();
        foreach (var pair in vars) s.Append(pair.Key).Append('=').Append(pair.Value).Append('\0');
        return Marshal.StringToHGlobalUni(s.Append('\0').ToString());
    }

    void Drain(SafeFileHandle pipe)
    {
        try
        {
            using (pipe)
            using (var stream = new FileStream(pipe, FileAccess.Read, 4096, false))
            {
                byte[] header = Encoding.UTF8.GetBytes("\r\n--- ComfyUI " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " ---\r\n");
                AppendLog(header, header.Length);
                byte[] buffer = new byte[8192];
                int n;
                while ((n = stream.Read(buffer, 0, buffer.Length)) > 0) AppendLog(buffer, n);
            }
        }
        catch (IOException) { } // Pipe closed when the service exited.
    }

    void AppendLog(byte[] bytes, int n)
    {
        // Keep draining the pipe even if the log is locked or the disk fills up.
        try
        {
            var info = new FileInfo(logPath);
            if (info.Exists && info.Length + n > LogLimit)
            {
                string previous = logPath + ".1";
                if (File.Exists(previous)) File.Replace(logPath, previous, null);
                else File.Move(logPath, previous);
            }
            using (var file = new FileStream(logPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                file.Write(bytes, 0, n);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public void Stop()
    {
        lock (gate)
        {
            if (job != IntPtr.Zero) { CloseHandle(job); job = IntPtr.Zero; }
            if (process != IntPtr.Zero)
            {
                WaitForSingleObject(process, 3000);
                CloseHandle(process);
                process = IntPtr.Zero;
                pid = 0;
            }
            if (reader != null && reader.IsAlive) reader.Join(500);
            reader = null;
            storage.Dispose();
        }
    }

    public void Dispose()
    {
        lock (gate) { disposed = true; Stop(); }
    }

    static void Check(bool ok) { if (!ok) throw new Win32Exception(Marshal.GetLastWin32Error()); }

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
    [DllImport("iphlpapi.dll")]
    static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int family, int kind, int reserved);
}
