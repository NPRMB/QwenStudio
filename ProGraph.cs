using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Map=System.Collections.Generic.Dictionary<string,object>;

internal sealed partial class Desk
{
    void Customize(Map graph, Map workflow, bool edit)
    {
        var nodes = ((IList)workflow["nodes"]).Cast<Map>().ToDictionary(n=>Convert.ToInt32(n["id"]));
        if(tune.Model.EndsWith(".gguf",StringComparison.OrdinalIgnoreCase))
        {
            Inputs(graph,"1")["unet_name"]=tune.Model;
            nodes[1]["widgets_values"]=new[]{tune.Model};
        }
        else
        {
            graph["1"]=ApiNode("UNETLoader",new Map{{"unet_name",tune.Model},{"weight_dtype","default"}});
            nodes[1]=UiNode(1,"UNETLoader",0,0,130,new object[]{tune.Model,"default"},new string[0],new[]{"MODEL"});
        }
        string device=tune.Memory==2?"cpu":"default";
        Inputs(graph,"2")["clip_name"]=tune.Encoder;
        Inputs(graph,"2")["device"]=device;
        nodes[2]["widgets_values"]=new object[]{tune.Encoder,"qwen_image",device};
        Inputs(graph,"7")["sampler_name"]=tune.Sampler;
        nodes[7]["widgets_values"]=new[]{tune.Sampler};
        string schedule=NoiseSchedule((string)Inputs(graph,"8")["sigmas"]);
        Inputs(graph,"8")["sigmas"]=schedule;
        nodes[8]["widgets_values"]=new[]{schedule};
        if(tune.Memory!=0)
        {
            var v=Inputs(graph,"11");
            v["tile_size"]=512;v["overlap"]=64;v["temporal_size"]=64;v["temporal_overlap"]=8;
            graph["11"]=ApiNode("VAEDecodeTiled",v);
            nodes[11]=UiNode(11,"VAEDecodeTiled",1600,100,215,new object[]{512,64,64,8},new[]{"samples","vae"},new[]{"IMAGE"});
        }
        if(edit || tune.Device!="auto" || tune.Precision!="default")
        {
            graph["13"]=ApiNode("QwenImage21Cache", new Map {
                {"model",new object[]{"1",0}},{"device",tune.Device},{"dtype",tune.Precision}
            });
            nodes[13]=UiNode(13,"QwenImage21Cache",400,0,130,new object[]{tune.Device,tune.Precision},new[]{"model"},new[]{"MODEL"});
            Inputs(graph,"6")["model"]=new object[]{"13",0};
            if(!edit) {
                nodes[4]["pos"]=new[]{400,200}; nodes[5]["pos"]=new[]{400,650};
            }
        }
        if(tune.Cfg>1)
        {
            object negative;
            if(edit)
            {
                Inputs(graph,"4")["negative_prompt"]=tune.Negative;
                ((IList)nodes[4]["widgets_values"])[1]=tune.Negative;
                negative=new object[]{"4",1};
            }
            else
            {
                graph["16"]=ApiNode("CLIPTextEncode",new Map{{"clip",new object[]{"2",0}},{"text",tune.Negative}});
                nodes[16]=UiNode(16,"CLIPTextEncode",400,410,160,new object[]{tune.Negative},new[]{"clip"},new[]{"CONDITIONING"});
                nodes[5]["pos"]=new[]{400,650};
                negative=new object[]{"16",0};
            }
            graph["6"]=ApiNode("CFGGuider",new Map{
                {"model",Inputs(graph,"6")["model"]},{"positive",new object[]{"4",0}},
                {"negative",negative},{"cfg",tune.Cfg}});
            nodes[6]=UiNode(6,"CFGGuider",800,0,155,new object[]{tune.Cfg},
                new[]{"model","positive","negative"},new[]{"GUIDER"});
        }
        RebuildLinks(graph,workflow,nodes.Values.ToList());
    }
}
