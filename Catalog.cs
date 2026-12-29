using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

internal static class Catalog
{
    public const string ModelRepo = "https://huggingface.co/abenzerps/Qwen-Image-2.1-Turbo-Quantized";
    public const string Revision = "4de83c75b119a35a7f09bd15f824cf4543de45f3";
    public const string ComfyVersion = "0.50.0";
    public const string GgufCommit = "6ea2651e7df66d7585f6ffee804b20e92fb38b8a";
    const string Release = "https://github.com/Comfy-Org/ComfyUI/releases/download/v" + ComfyVersion + "/";
    const string NodeUrl = "https://github.com/city96/ComfyUI-GGUF/archive/" + GgufCommit + ".zip";

    static Asset FileAsset(string id,string kind,string label,string file,long bytes,string digest,string url=null)
    {
        return new Asset { Id=id, Kind=kind, Label=label, FileName=Path.GetFileName(file), Bytes=bytes,
            Sha256=digest, Url=url ?? ModelRepo+"/resolve/"+Revision+"/"+file+"?download=true" };
    }

    // Pinned to release metadata, LFS object SHA-256 and the exact commit ZIP.
    // Refresh explicitly after validation. Never follow a mutable model branch.
    public static readonly Asset[] All = {
        FileAsset("cu126","engine","ComfyUI 0.50.0 · CUDA 12.6","ComfyUI_windows_portable_nvidia_cu126.7z",
            1861634192L,"13708eed38230bd4da56f689d46dea0e9308dcf487381baff997553f46b5d309",Release+"ComfyUI_windows_portable_nvidia_cu126.7z"),
        FileAsset("cu130","engine","ComfyUI 0.50.0 · CUDA 13.0","ComfyUI_windows_portable_nvidia.7z",
            1970315900L,"ee186ed7678eba4ce4afde6c1d4c0ff8eff708043fa7bf926c2bdb28e7b59f1d",Release+"ComfyUI_windows_portable_nvidia.7z"),
        FileAsset("gguf","plugin","ComfyUI-GGUF · city96","ComfyUI-GGUF-"+GgufCommit+".zip",
            38051L,"aad273a0b774684285b4496f6edff7e2293bd29d71ef89926d6861bfdf4947ac",NodeUrl),
        FileAsset("q40","model","GGUF · Q4_0","qwen-image-2.1-turbo-Q4_0.gguf",
            4134614176L,"b07cd52d7dd26e5e1934ec65fdc9e66501660c73ef058e996d4d7396480a28ed"),
        FileAsset("q4km","model","GGUF · Q4_K_M","qwen-image-2.1-turbo-Q4_K_M.gguf",
            4424021152L,"d28bd7607b3096b1348c77df4e82f3e0d39fcfafc68d23cbb8a8ee15bbb20746"),
        FileAsset("q5km","model","GGUF · Q5_K_M","qwen-image-2.1-turbo-Q5_K_M.gguf",
            5354108064L,"138ed6a8853b1839ff9272942930d83ae093fc9de41260d5468d10b44035c01d"),
        FileAsset("q6k","model","GGUF · Q6_K","qwen-image-2.1-turbo-Q6_K.gguf",
            6291535008L,"4af2964e810230db05edc647507880015df253f820c9240ebb3b871ef219e402"),
        FileAsset("q80","model","GGUF · Q8_0","qwen-image-2.1-turbo-Q8_0.gguf",
            7687189664L,"f81cc9c5220af9f5e2651a61f5cce9213125023c0eda806ef7e340bcb3e03f7b"),
        FileAsset("int8","model","INT8 ConvRot","qwen-image-2.1-turbo-int8_convrot.safetensors",
            7256796856L,"6905b479daea0d7648cd102a21b6eb4d5bdecc0bc80ea6d9059b7998f1e9ac0d"),
        FileAsset("fp8","model","FP8","qwen-image-2.1-turbo-fp8.safetensors",
            7133546412L,"91c94b061a3fdd6271d59b9062149d98a0664d9445735b32a57fe91d83f43a79"),
        FileAsset("nvfp4","model","NVFP4 · Blackwell","qwen-image-2.1-turbo-NVFP4.safetensors",
            4197574688L,"6f440aebb33591ef780bf8b4f373c8b254fca5906c749abf0e34ef73af39d9c4"),
        FileAsset("te8","encoder","Qwen3-VL · INT8","text_encoders/qwen3vl_8b_int8_convrot.safetensors",
            9350798360L,"8bfd0f6e12abf2d2d697ecc888e5e90b0d6741d6708f05799f53afa560452e8f"),
        FileAsset("te16","encoder","Qwen3-VL · BF16","text_encoders/qwen3vl_8b_bf16.safetensors",
            17534334616L,"68bdc82bc1b66851162ae656225e7e2068166b603db19bd5d5a3b90eb12669a9"),
        FileAsset("vae","vae","Qwen Image 2.1 · BF16 VAE","vae/qwen_image_2.1_vae_bf16.safetensors",
            675509688L,"bb21f7473051e1ac368515dd3f2e15cd44d7a11748ee8823e1ddca3e4876b7c9")
    };

    public static Asset Get(string id)
    {
        var found=All.FirstOrDefault(a=>String.Equals(a.Id,id,StringComparison.Ordinal));
        if(found==null) throw new ArgumentException("资源不在锁定清单中："+id);
        return found;
    }

    public static Asset[] Required(Plan p)
    {
        var engine=Get(p.EngineId); var model=Get(p.ModelId); var encoder=Get(p.EncoderId);
        if(engine.Kind!="engine" || model.Kind!="model" || encoder.Kind!="encoder")
            throw new ArgumentException("环境组件与类型不匹配，请重新选择。");
        var files=new List<Asset>{engine,model,encoder,Get("vae")};
        if(model.FileName.EndsWith(".gguf",StringComparison.OrdinalIgnoreCase)) files.Add(Get("gguf"));
        return files.ToArray();
    }

    public static string PythonLabel(string engineId)
    {
        switch(engineId)
        {
            case "cu126":return "Python 3.12.10 · CUDA 12.6";
            case "cu130":return "Python 3.13.14 · CUDA 13.0";
            default: return "未知便携包";
        }
    }

    // Use the driver API, not the installed toolkit or an NVML display string.
    internal static int Compute(Rig h)
    {
        if(h==null)return 0;
        int sm;
        var m=Regex.Match(h.Fingerprint??"",@"^sm(\d+)-");
        return m.Success && int.TryParse(m.Groups[1].Value,out sm)?sm:0;
    }
    internal static bool Compatible(Rig h,string id)
    {
        int sm=Compute(h);
        if(sm<60)return false;
        if(id=="cu126")return sm<100 && h.CudaVersion>=12000;
        if(id=="cu130")return sm>=75 && h.CudaVersion>=13000;
        return false;
    }
    internal static string Alternate(Plan p)
    {
        if(!p.AutoEngine || !Compatible(p.Hardware,p.EngineId))return null;
        string alt=p.EngineId=="cu126"?"cu130":"cu126";
        return Compatible(p.Hardware,alt)?alt:null;
    }
    internal static void RequireCompatible(Plan p)
    {
        if(p.Hardware!=null && (!p.Hardware.Supported || !Compatible(p.Hardware,p.EngineId)))
            throw new InvalidOperationException("显卡或驱动无法使用所选运行包，请返回第一步重新检测。");
    }

    // These capacity tiers only seed the initial plan; calibration and explicit
    // user choices take precedence. Do not let momentary VRAM usage change it.
    public static Plan Recommend(Rig h)
    {
        if(h==null) throw new ArgumentNullException("h");
        string name=h.Gpu ?? "";
        bool old=Regex.IsMatch(name,@"\b(?:GTX|GT|MX)\s*(?:10\d\d|9\d\d|[123]\d\d)\b|\b(?:PASCAL|QUADRO P\d+|TESLA [PV]\d+|TITAN [VX])\b",RegexOptions.IgnoreCase);
        var detected=Regex.Match(h.Fingerprint ?? "",@"^sm(\d+)-");
        if(detected.Success)old=Int32.Parse(detected.Groups[1].Value)<75;
        string engine=Compatible(h,"cu130")?"cu130":Compatible(h,"cu126")?"cu126":old?"cu126":"cu130";
        int size=h.VramMB>=7680 && h.RamMB>=18432 ? 1024 : h.VramMB>=5632 ? 768 : 512;
        string model=h.VramMB<7680 ? "q40" : h.VramMB<9728 ? "q4km" :
                     h.VramMB<11776 ? "q5km" : h.VramMB<15360 ? "q6k" : "int8";
        if(old && model=="int8") model="q80";
        if(h.RamMB>0 && h.RamMB<18432 && h.VramMB<15360) model=h.VramMB<7680?"q40":"q4km";
        return new Plan { Hardware=h, EngineId=engine, ModelId=model, EncoderId=h.VramMB>=31744 && h.RamMB>=47104 ? "te16":"te8",Size=size };
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MemoryInfo { public ulong Total,Free,Used; }

    [StructLayout(LayoutKind.Sequential)]
    struct SystemMemory
    {
        public uint Length,Percent;
        public ulong Total,Free,Commit,FreeCommit,Virtual,FreeVirtual,Reserved;
    }

    [StructLayout(LayoutKind.Explicit,Size=64)]
    struct HostArchitecture { [FieldOffset(0)]public ushort Architecture; }

    // Probe the Windows system drivers only, without creating a CUDA context
    // or trusting a binary from the current/download directory.
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref SystemMemory info);
    [DllImport("kernel32.dll")] static extern bool GetPhysicallyInstalledSystemMemory(out ulong kilobytes);
    [DllImport("kernel32.dll")] static extern void GetNativeSystemInfo(out HostArchitecture info);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("nvcuda.dll")] static extern int cuInit(uint flags);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("nvcuda.dll")] static extern int cuDriverGetVersion(out int version);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("nvcuda.dll")] static extern int cuDeviceGetCount(out int count);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("nvcuda.dll")] static extern int cuDeviceGet(out int device,int ordinal);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("nvcuda.dll",ExactSpelling=true,CharSet=CharSet.Ansi)] static extern int cuDeviceGetName(StringBuilder name,int len,int device);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("nvcuda.dll")] static extern int cuDeviceTotalMem_v2(out UIntPtr bytes,int device);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("nvcuda.dll")] static extern int cuDeviceGetAttribute(out int value,int attribute,int device);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("nvcuda.dll",ExactSpelling=true,CharSet=CharSet.Ansi)] static extern int cuDeviceGetPCIBusId(StringBuilder id,int len,int device);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("nvcuda.dll")] static extern int cuDeviceGetUuid(out Guid id,int device);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("nvml.dll")] static extern int nvmlInit_v2();
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("nvml.dll")] static extern int nvmlShutdown();
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("nvml.dll",ExactSpelling=true,CharSet=CharSet.Ansi)] static extern int nvmlSystemGetDriverVersion(StringBuilder value,uint len);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("nvml.dll",ExactSpelling=true,CharSet=CharSet.Ansi)] static extern int nvmlDeviceGetHandleByPciBusId_v2(string id,out IntPtr handle);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetMemoryInfo(IntPtr handle,out MemoryInfo info);

    const ulong MiB=1024*1024;
    static int MB(ulong bytes) { return (int)Math.Min((ulong)Int32.MaxValue,bytes/MiB); }
    static string Key(string text)
    {
        using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(text))).Replace("-","").Substring(0,24);
    }

    static string WindowsValue(string name)
    {
        return Convert.ToString(Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion",name,""));
    }

    static Rig Host()
    {
        var host=new Rig {Gpu="未检测到 NVIDIA 独显",FreeVramMB=-1};
        var info=new SystemMemory {Length=(uint)Marshal.SizeOf(typeof(SystemMemory))};
        if(GlobalMemoryStatusEx(ref info))
        {
            host.RamMB=MB(info.Total);
            host.FreeRamMB=MB(info.Free);
        }
        ulong physical;
        if(GetPhysicallyInstalledSystemMemory(out physical) && physical>0)host.RamMB=MB(physical*1024);
        host.Cpu=Convert.ToString(Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0","ProcessorNameString","")).Trim();
        int build;
        Int32.TryParse(WindowsValue("CurrentBuildNumber"),out build);
        host.SystemName=(build>=22000?"Windows 11":build>=10240?"Windows 10":"Windows")+" "+WindowsValue("DisplayVersion")+" ("+build+")";
        HostArchitecture machine;
        GetNativeSystemInfo(out machine);
        if (machine.Architecture!=9 || !Environment.Is64BitProcess || build<10240)
            host.Warning="需要 Windows 10/11 x64 和 64 位程序。";
        else host.SystemName+=" x64";
        return host;
    }

    static int CudaAttribute(int dev,int attr)
    {
        int result;
        return cuDeviceGetAttribute(out result,attr,dev)==0?result:-1;
    }

    static string AsVersion(int value)
    {
        return value>0?(value/1000)+"."+(value%1000/10):"未知";
    }

    static Rig Inspect(Rig host,int index,int cudaVersion,bool nvml)
    {
        int dev;
        if(cuDeviceGet(out dev,index)!=0 || CudaAttribute(dev,18)!=0)return null;
        var name=new StringBuilder(256);
        UIntPtr bytes;
        if(cuDeviceGetName(name,name.Capacity,dev)!=0 || cuDeviceTotalMem_v2(out bytes,dev)!=0)return null;
        int major=CudaAttribute(dev,75),minor=CudaAttribute(dev,76);
        int sm=major>0&&minor>=0?major*10+minor:0;
        var gpu=new Rig {Gpu=name.ToString(),GpuIndex=index,CudaVersion=cudaVersion,Driver=host.Driver,VramMB=MB(bytes.ToUInt64()),
            FreeVramMB=-1,RamMB=host.RamMB,FreeRamMB=host.FreeRamMB,Cpu=host.Cpu,SystemName=host.SystemName};
        var pci=new StringBuilder(32);
        if(nvml && cuDeviceGetPCIBusId(pci,pci.Capacity,dev)==0)
        {
            try
            {
                IntPtr handle;
                MemoryInfo usage;
                if(nvmlDeviceGetHandleByPciBusId_v2(pci.ToString(),out handle)==0 &&
                   nvmlDeviceGetMemoryInfo(handle,out usage)==0 && usage.Total>0 && usage.Total<MiB*1048576)
                {
                    gpu.VramMB=MB(usage.Total);
                    if(usage.Free<=usage.Total)gpu.FreeVramMB=MB(usage.Free);
                }
            }
            catch (EntryPointNotFoundException) { }
        }
        // A fingerprint identifies this physical GPU, not its current ordinal,
        // driver revision, transient free VRAM, or changing UI process load.
        Guid uid=Guid.Empty;
        try { if(cuDeviceGetUuid(out uid,dev)!=0)uid=Guid.Empty; }catch(EntryPointNotFoundException) { }
        gpu.Fingerprint="sm"+sm+"-"+Key(uid+"|"+gpu.Gpu+"|"+(gpu.VramMB+512)/1024+"|"+(gpu.RamMB+512)/1024);
        gpu.Supported=Compatible(gpu,"cu126")||Compatible(gpu,"cu130");
        var notes=new List<string>();
        if(sm==0)notes.Add("无法读取显卡计算能力，请检查 NVIDIA 驱动并重新检测。");
        else if(sm<60)notes.Add("本版仅适配 NVIDIA Pascal（GTX 10 系列）及更新架构。");
        else if(cudaVersion<=0)notes.Add("无法读取驱动支持的 CUDA 版本，请重新检测。");
        else if(!gpu.Supported)
            notes.Add("驱动报告 CUDA "+AsVersion(cudaVersion)+"。请更新 NVIDIA 驱动至支持 CUDA "+
                (sm>=100?"13.0（此架构不能用本版 12.6 包）":"12.6 或更高")+"，再重新检测。");
        else {
            if(cudaVersion<12060)
                notes.Add("驱动报告 CUDA "+AsVersion(cudaVersion)+"，将尝试 12.6 同系列兼容模式。部分功能可能受限，建议更新驱动并保留试跑。");
            else if(sm>=75&&cudaVersion<13000)
                notes.Add("已按当前驱动选择 CUDA 12.6，可继续配置。");
            if(gpu.VramMB<5632 || (gpu.RamMB>0&&gpu.RamMB<15360))
                notes.Add("显存或内存偏小，建议从 512 像素开始，可能无法完成推理。");
            if(gpu.FreeVramMB>=0&&gpu.FreeVramMB<4096)notes.Add("当前空闲显存偏少，建议先关闭占用显卡的程序。");
            if(gpu.FreeRamMB>0&&gpu.FreeRamMB<8192)notes.Add("当前可用内存少于 8 GiB，建议先关闭占用内存的程序。");
        }
        gpu.Warning=String.Join(" ",notes);
        return gpu;
    }
    public static Rig Detect() { return Devices()[0]; }

    public static Rig[] Devices()
    {
        var host=Host();
        if(!String.IsNullOrEmpty(host.Warning))return new[]{host};
        bool nvml=false;
        var cards=new List<Rig>();
        try
        {
            int count,version;
            int err=cuInit(0);
            if(err==0 && cuDeviceGetCount(out count)==0 && cuDriverGetVersion(out version)==0)
            {
                host.Driver="CUDA "+AsVersion(version);
                try
                {
                    nvml=nvmlInit_v2()==0;
                    var number=new StringBuilder(128);
                    if(nvml && nvmlSystemGetDriverVersion(number,(uint)number.Capacity)==0)
                        host.Driver=number+" · "+host.Driver;
                }
                catch (DllNotFoundException) { }
                catch (EntryPointNotFoundException) { }
                for(int i=0;i<count;i++)
                {
                    Rig gpu=Inspect(host,i,version,nvml);
                    if(gpu!=null)cards.Add(gpu);
                }
            }
            else if(err==0)host.Warning="无法读取 NVIDIA 设备数量或驱动版本，请重新检测或更新驱动。";
            else if(err!=0)host.Warning="无法初始化 NVIDIA CUDA（错误 "+err+"）。请检查独显和 NVIDIA 驱动。";
        }
        catch (DllNotFoundException) { host.Warning="未找到 NVIDIA 驱动，请安装后重新检测。"; }
        catch (EntryPointNotFoundException) { host.Warning="NVIDIA 驱动版本过旧，请升级后重新检测。"; }
        catch (BadImageFormatException) { host.Warning="NVIDIA 驱动架构不匹配，请安装 x64 驱动。"; }
        finally
        {
            if(nvml)try {nvmlShutdown();} catch(EntryPointNotFoundException){}
        }
        if(cards.Count!=0)return cards.OrderByDescending(g=>g.Supported).ThenByDescending(g=>g.VramMB).ThenBy(g=>g.GpuIndex).ToArray();
        if(String.IsNullOrEmpty(host.Warning))host.Warning="需要可见的 NVIDIA 独立显卡，请检查显卡、驱动和设备可见性。";
        return new[]{host};
    }

    static int DiskNumber(string query,string field)
    {
        using(var search=new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage",query))
        {
            search.Options.Timeout=TimeSpan.FromSeconds(3);
            using(var values=search.Get())
            {
                foreach(ManagementObject v in values)
                    using(v)if(v[field]!=null)return Convert.ToInt32(v[field]);
            }
        }
        return -1;
    }

    public static string DiskType(string path)
    {
        try
        {
            string volume=Path.GetPathRoot(Path.GetFullPath(path));
            if(volume.Length<2 || volume[1]!=':')return "未知";
            int letter=Char.ToUpperInvariant(volume[0]);
            int n=DiskNumber("SELECT DiskNumber FROM MSFT_Partition WHERE DriveLetter="+letter,"DiskNumber");
            if(n>=0)
            {
                if(DiskNumber("SELECT BusType FROM MSFT_Disk WHERE Number="+n,"BusType")==17)return "NVMe SSD";
                int medium=DiskNumber("SELECT MediaType FROM MSFT_PhysicalDisk WHERE DeviceId='"+n+"'","MediaType");
                if(medium==4)return "SSD";
                if(medium==3)return "HDD";
            }
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex.Message); }
        return "未知";
    }
}
