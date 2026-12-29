using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

internal sealed class Asset
{
    // Kind = engine, plugin, model, encoder, vae
    public string Id, Kind, Label, FileName, Url, Sha256;
    public long Bytes;
}
internal sealed class Rig
{
    public string Gpu="", Driver="", Cpu="", SystemName="", Warning="";
    public int CudaVersion;
    public int VramMB, FreeVramMB, RamMB, FreeRamMB, GpuIndex;
    public bool Supported;
    public string Fingerprint="";
}
internal sealed class Plan
{
    public string Home="", Downloads="", ImportFrom="";
    public string EngineId="", ModelId="", EncoderId="";
    public int Size=1024;
    public bool Calibrate, Shortcut=true;
    public Rig Hardware;
    public bool AutoEngine=true;
    public bool PreferShared=true, BindExternal;
    public string SharedRoot="";
    public Dictionary<string,string> Sources=new Dictionary<string,string>();
    public bool Shared {get{return !String.IsNullOrWhiteSpace(SharedRoot);}}
    public string Runtime {get{return Shared?SharedRoot:Engine;}}
    public string Work {get{return Shared?Path.Combine(Home,"Workspace"):Path.Combine(Engine,"ComfyUI");}}
    public string Engine { get {return Path.Combine(Home,"Engine");} }
}
internal sealed class Item
{
    public Asset Asset;
    // Status = installed, local, missing, invalid, incompatible, reusable
    public bool Indexed;
    public Item Snapshot(){return (Item)MemberwiseClone();}
    public string Status="missing", Path="", Detail="";
    public bool Ready { get {return Status=="installed"||Status=="local"||Status=="reusable";} }
}
internal sealed class BenchResult
{
    public int Size;
    public double Seconds;
    public int PeakMB;
    public string Summary="";
}
