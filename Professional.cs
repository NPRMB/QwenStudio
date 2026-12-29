using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Map = System.Collections.Generic.Dictionary<string,object>;

internal sealed partial class Desk
{
    // Advanced settings are intentionally session-only. A new launch uses
    // the exact original workflow and the user's usual size/seed controls.
    sealed class Tuning
    {
        public bool Pro, Preview;
        public int Width, Height, Steps=8, Copies=1, Memory=StudioSetup.SmallGpu?1:0;
        public double Cfg=1;
        public string Negative="", Sampler="euler", Device=StudioSetup.SmallGpu?"cpu":"auto", Precision="default";
        public string Model=StudioSetup.MainModel, Encoder=StudioSetup.TextModel;
    }
    Tuning tune = new Tuning();
    readonly string[] sampleKeys={"euler","euler_ancestral","heun","dpmpp_2m","dpmpp_2m_sde","lms"};
    readonly string[] sampleLabels={"Euler","Euler a","Heun","DPM++ 2M","DPM++ 2M SDE","LMS"};
    readonly double[] scales={1,1.5,2,2.5,3,3.5,4,5,6,7,8};
    readonly string[] devices={"auto","gpu","cpu","off"}, precisions={"default","int8","int4"};
    readonly int[,] presets={{0,0},{0,0},{512,512},{768,768},{1024,1024},{1536,1536},{2048,2048},{2400,1792},{1792,2400},{2528,1696},{1696,2528},{2752,1536},{1536,2752}};
    int outputW, outputH;
    bool loadingOptions;
    int W { get {return tune.Width>0?tune.Width:widths[ratio];} }
    int H { get {return tune.Height>0?tune.Height:heights[ratio];} }
    bool ProOpen {get{return At<Border>("proSheet").Visibility==Visibility.Visible;}}
    ComboBox C(string id){return At<ComboBox>(id);}
    void Options(string key,int selected,params string[] values)
    {
        var c=C(key);
        c.ItemsSource=values;
        c.SelectedIndex=Math.Max(0,selected);
    }
    void SetupProfessional()
    {
        B("advanced").Click+=delegate{OpenAdvanced();};
        B("changeCustom").Click+=delegate{OpenAdvanced();};
        B("dismissPro").Click+=delegate{HideMenus();};
        B("cancelPro").Click+=delegate{HideMenus();};
        B("resetPro").Click+=delegate{ApplyTuning(new Tuning());};
        B("usePro").Click+=delegate{CommitOptions();};
        B("prevResult").Click+=delegate{BrowseResult(-1);};
        B("nextResult").Click+=delegate{BrowseResult(1);};
        C("custom").SelectionChanged+=delegate {
            if(loadingOptions)return;
            int k=C("custom").SelectedIndex;
            if(k==0) { Box("widthInput").Text=widths[ratio].ToString(); Box("heightInput").Text=heights[ratio].ToString(); }

            if(k>1)
            {
                Box("widthInput").Text=presets[k,0].ToString();
                Box("heightInput").Text=presets[k,1].ToString();
            }
            OptionNote();
        };
        foreach(string key in new[]{"cfg","kvDevice","memory","sampler","copies","model","encoder","kvFormat"})
            C(key).SelectionChanged+=delegate{OptionNote();};
        foreach(string key in new[]{"widthInput","heightInput","stepsInput"})
            Box(key).TextChanged+=delegate{OptionNote();};
    }
    void Weights(string id,string folder,string selected,bool main)
    {
        string[] available=new[]{selected}.Concat(StudioSetup.Eligible(main?"model":"encoder"))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        Options(id,0,available);
        C(id).ToolTip=selected+"\n通过环境管理更换模型，确保文件已经通过验证。";
    }
    void OpenAdvanced()
    {
        if(Busy)return;
        loadingOptions=true;
        try
        {
            int preset=tune.Width==0?0:1;
            for(int i=2;i<presets.GetLength(0);i++)
                if(tune.Width==presets[i,0] && tune.Height==presets[i,1])preset=i;
            Options("custom",preset,"沿用主界面画幅 / 跟随原图","自定义宽高","512 × 512","768 × 768","1024 × 1024",
                "1536 × 1536","2048 × 2048   ·   1:1","2400 × 1792   ·   4:3","1792 × 2400   ·   3:4",
                "2528 × 1696   ·   3:2","1696 × 2528   ·   2:3","2752 × 1536   ·   16:9","1536 × 2752   ·   9:16");
            Box("widthInput").Text=outputW.ToString();
            Box("heightInput").Text=outputH.ToString();
            Options("sampler",Array.IndexOf(sampleKeys,tune.Sampler),sampleLabels);
            Box("stepsInput").Text=tune.Steps.ToString();
            Options("cfg",Array.IndexOf(scales,tune.Cfg),scales.Select(n=>n.ToString("0.0",CultureInfo.InvariantCulture)).ToArray());
            Options("copies",tune.Copies-1,Enumerable.Range(1,8).Select(n=>n+" 张").ToArray());
            Box("negative").Text=tune.Negative;
            Weights("model","diffusion_models",tune.Model,true);
            Weights("encoder","text_encoders",tune.Encoder,false);
            Options("memory",tune.Memory,"自动调度（推荐）","分块解码 · 降低 VAE 峰值","CPU 编码 + 分块解码");
            Options("kvDevice",Array.IndexOf(devices,tune.Device),"自动 · 优先显存","GPU · 显存","CPU · 内存","关闭 · 每步重新计算");
            Options("kvFormat",Array.IndexOf(precisions,tune.Precision),"默认精度（推荐）","INT8","INT4");
            At<CheckBox>("showDraft").IsChecked=tune.Preview;
            L("proStatus").Text=(tune.Pro?"当前为专业模式":"当前为推荐模式")+"   ·   重开后恢复推荐";
        }
        catch (Exception ex) {Say("读取专业设置失败  ·  "+ex.Message);return;}
        finally {loadingOptions=false;}
        OptionNote();
        var sheet=At<Border>("proSheet");
        At<Grid>("workspace").IsEnabled=false;
        At<Grid>("scrim").Background=Paint("65000000");
        At<Grid>("scrim").Visibility=sheet.Visibility=Visibility.Visible;
        B("dismissPro").Focus();
        ShowPop(sheet);SetAmbient();
    }
    void OptionNote()
    {
        if(loadingOptions)return;
        bool cfg=C("cfg").SelectedIndex>0;
        Box("negative").IsEnabled=cfg;
        L("negativeLabel").Text=cfg?"负面提示词":"负面提示词 · CFG 1 时不生效";
        C("kvFormat").IsEnabled=C("kvDevice").SelectedIndex!=3;
        At<Grid>("customFields").IsEnabled=C("custom").SelectedIndex==1;
        int steps,w,h;
        string warning="";
        if(!int.TryParse(Box("stepsInput").Text,out steps) || steps<1 || steps>32)
            warning="请输入 1 到 32 的整数步数。";
        if(C("custom").SelectedIndex>0 && (!int.TryParse(Box("widthInput").Text,out w) ||
            !int.TryParse(Box("heightInput").Text,out h) || w<256 || h<256 || w>4096 || h>4096 ||
            w%32!=0 || h%32!=0 || (long)w*h> 4608000))
            warning="宽高填 256 至 4096 之间的 32 的整数倍，总像素不超过 460.8 万。";
        B("usePro").IsEnabled=warning=="";
        bool experimental=steps!=8 || cfg || C("sampler").SelectedIndex!=0;
        L("proNote").Foreground=Tone(warning!=""?"warning":"dim");
        L("proNote").Text=warning!=""?warning: (experimental?
            "实验参数可能影响画质和耗时。非 8 步采用 Turbo 曲线插值，CFG 大于 1 会增加计算。":
            "推荐 Euler、8 步、CFG 1。逐张生成可降低显存峰值，结果按种子分别保存。")+
            (C("custom").SelectedIndex>=5 || C("kvDevice").SelectedIndex==1 ?
             " 大尺寸或 GPU 缓存可能超出 8 GB 显存。":" 设置对文生图和图生图同时生效。");
    }
    void CommitOptions()
    {
        OptionNote();
        if(!B("usePro").IsEnabled)return;
        var n=new Tuning {Pro=true,Steps=int.Parse(Box("stepsInput").Text),
            Sampler=sampleKeys[C("sampler").SelectedIndex],Cfg=scales[C("cfg").SelectedIndex],
            Copies=C("copies").SelectedIndex+1,Memory=C("memory").SelectedIndex,
            Negative=Box("negative").IsEnabled?Box("negative").Text.Trim():"",
            Device=devices[C("kvDevice").SelectedIndex],
            Precision=C("kvFormat").IsEnabled?precisions[C("kvFormat").SelectedIndex]:"default",
            Preview=At<CheckBox>("showDraft").IsChecked==true,
            Model=(string)C("model").SelectedItem,Encoder=(string)C("encoder").SelectedItem};
        if(C("custom").SelectedIndex>0)
        {
            n.Width=int.Parse(Box("widthInput").Text);
            n.Height=int.Parse(Box("heightInput").Text);
        }
        ApplyTuning(n);
    }
    void ApplyTuning(Tuning settingsToUse)
    {
        if(Busy)return;
        tune=settingsToUse;
        HideMenus();
        L("advancedLabel").Text=tune.Pro?"专业 · "+tune.Copies+" 张":"高级设置";
        B("advanced").SetResourceReference(Control.ForegroundProperty,tune.Pro?"mint":"dim");
        UpdateDimensions();
        elapsed.Reset();Fill(0);Refresh();
        Say(tune.Pro?"专业模式   ·   CFG "+tune.Cfg+"   ·   "+tune.Copies+" 张"+(tune.Preview?"   ·   采样预览":""):"已恢复推荐模式");
    }
    string SamplingLabel()
    {
        return sampleLabels[Array.IndexOf(sampleKeys,tune.Sampler)]+"   ·   "+tune.Steps+" 步";
    }
    string NoiseSchedule(string original)
    {
        if(tune.Steps==8)return original;
        var inv=CultureInfo.InvariantCulture;
        double[] sigmas=original.Split(',').Select(s=>Double.Parse(s,inv)).ToArray();
        var values=new List<string>();
        for(int i=0;i<tune.Steps;i++)
        {
            double t=(sigmas.Length-1.0)*i/tune.Steps;
            int j=(int)t;
            values.Add((sigmas[j]+(sigmas[j+1]-sigmas[j])*(t-j)).ToString("0.########",inv));
        }
        values.Add("0");
        return String.Join(", ",values);
    }
}
