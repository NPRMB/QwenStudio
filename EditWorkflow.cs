using System;
using System.Collections;
using System.Collections.Generic;
using Map = System.Collections.Generic.Dictionary<string,object>;

internal sealed partial class Desk
{
    static Map ApiNode(string type, Map inputs)
    {
        return new Map {{"class_type",type},{"inputs",inputs}};
    }

    static Map UiNode(int id, string type, int x, int y, int height, object[] values, string[] inputNames, string[] outputNames)
    {
        var inputs = new List<Map>();
        foreach (string name in inputNames) inputs.Add(new Map {{"name",name}});
        var outputs = new List<Map>();
        foreach (string name in outputNames)
        {
            string outputType = type=="TextEncodeQwenImage21" ? (name=="latent"?"LATENT":"CONDITIONING") : name;
            outputs.Add(new Map {{"name",name},{"type",outputType},{"slot_index",outputs.Count},{"links",new List<int>()}});
        }
        return new Map {
            {"id",id},{"type",type},{"pos",new[]{x,y}},{"size",new[]{320,height}},
            {"order",id},{"flags",new Map()},{"mode",0},{"inputs",inputs},{"outputs",outputs},
            {"properties",new Map {{"Node name for S&R",type}}},{"widgets_values",values}
        };
    }

    void MakeEditGraph(Map graph, Map workflow, string text, string[] names)
    {
        var encoder = new Map {
            {"clip",new object[]{"2",0}},{"vae",new object[]{"3",0}},
            {"prompt",text},{"negative_prompt",""},{"resolution",Resolution}
        };
        graph["4"] = ApiNode("TextEncodeQwenImage21",encoder);
        graph["13"] = ApiNode("QwenImage21Cache", new Map {
            {"model",new object[]{"1",0}},{"device","auto"},{"dtype","default"}
        });
        Inputs(graph,"6")["model"] = new object[]{"13",0};
        if (AutoSize)
        {
            graph.Remove("5");
            Inputs(graph,"10")["latent_image"] = new object[]{"4",2};
        }
        Inputs(graph,"12")["filename_prefix"]="qwen21_edit";
        var nodes = new List<Map>();
        foreach (Map node in (IList)workflow["nodes"])
        {
            int id = Convert.ToInt32(node["id"]);
            if (id==4 || (id==5 && AutoSize)) continue;
            if (id==5) node["pos"] = new[]{400,650};
            if (id==12) node["widgets_values"]=new[]{"qwen21_edit"};
            nodes.Add(node);
        }
        nodes.Add(UiNode(13,"QwenImage21Cache",400,0,120,new object[]{"auto","default"},new[]{"model"},new[]{"MODEL"}));
        var inputNames = new List<string>{"clip"};
        for(int i=0;i<names.Length;i++)
        {
            int id=14+i;
            string key="images.image_"+(i+1);
            graph[id.ToString()]=ApiNode("LoadImage",new Map{{"image",names[i]}});
            encoder[key]=new object[]{id.ToString(),0};
            inputNames.Add(key);
            nodes.Add(UiNode(id,"LoadImage",-400,i*420,350,new object[]{names[i],"image"},new string[0],new[]{"IMAGE","MASK"}));
        }
        inputNames.Add("vae");
        nodes.Add(UiNode(4,"TextEncodeQwenImage21",400,205,370,new object[]{text,"",Resolution},
            inputNames.ToArray(),new[]{"positive","negative","latent"}));

        RebuildLinks(graph,workflow,nodes);
    }
    static void RebuildLinks(Map graph, Map workflow, List<Map> nodes)
    {
        // Build the drag-and-drop workflow links from the exact graph submitted to the API.
        var byId = new Dictionary<int,Map>();
        foreach(Map node in nodes)
        {
            byId.Add(Convert.ToInt32(node["id"]),node);
            foreach(Map pin in (IList)node["outputs"]) pin["links"]=new List<int>();
        }
        var links = new List<object[]>();
        foreach(Map node in nodes)
        {
            int target=Convert.ToInt32(node["id"]), slot=0;
            foreach(Map input in (IList)node["inputs"])
            {
                var wire=(IList)Inputs(graph,target.ToString())[(string)input["name"]];
                int source=Convert.ToInt32(wire[0]), outputSlot=Convert.ToInt32(wire[1]);
                Map pin=M(((IList)byId[source]["outputs"])[outputSlot]);
                int link=links.Count+1;
                input["type"]=pin["type"];
                input["link"]=link;
                ((List<int>)pin["links"]).Add(link);
                links.Add(new object[]{link,source,outputSlot,target,slot++,pin["type"]});
            }
        }
        workflow["nodes"]=nodes;
        workflow["links"]=links;
        workflow["last_node_id"]=System.Linq.Enumerable.Max(byId.Keys);
        workflow["last_link_id"]=links.Count;
    }
}
