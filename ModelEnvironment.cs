using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace FancyEngine;

public static partial class SceneWallpaper
{
    sealed record CameraKey(double Time, double[][] Pose);
    sealed record CameraClip(double Duration, CameraKey[] Keys);
    sealed record PointLight(double[] Position, double[] ColorRadius);
    sealed class ModelEnvironment
    {
        public List<CameraClip> Clips { get; } = new();
        public List<PointLight> Lights { get; } = new();
        public double[] Ambient { get; set; } = [0,0,0];
        public double[] Sky { get; set; } = [0,0,0];
    }

    static ModelEnvironment ReadEnvironment(JsonElement root, SceneVfs vfs, Dictionary<string,JsonElement> props)
    {
        var env = new ModelEnvironment();
        double[] V(JsonElement e,string key,double x=0,double y=0,double z=0)
        {
            var v=ReadVec3Prop(e,key,props,x,y,z);
            return [v.X,v.Y,v.Z];
        }
        if(root.TryGetProperty("general",out var gen) && gen.ValueKind==JsonValueKind.Object)
        {
            env.Ambient=V(gen,"ambientcolor");
            env.Sky=V(gen,"skylightcolor");
        }
        foreach(var o in root.GetProperty("objects").EnumerateArray())
        {
            if(o.ValueKind!=JsonValueKind.Object || ReadStringProp(o,"light",props)!="point" || !ReadBoolProp(o,"visible",props,true)) continue;
            var c=V(o,"color",1,1,1);
            double k=ReadNumberProp(o,"intensity",props,1);
            env.Lights.Add(new(V(o,"origin"),[c[0]*k,c[1]*k,c[2]*k,ReadNumberProp(o,"radius",props,1)]));
            if(env.Lights.Count==4) break;
        }
        if(!root.TryGetProperty("camera",out var camera) || camera.ValueKind!=JsonValueKind.Object ||
           !camera.TryGetProperty("paths",out var paths) || paths.ValueKind!=JsonValueKind.Array) return env;
        foreach(var file in paths.EnumerateArray())
        {
            if(file.ValueKind!=JsonValueKind.String || vfs.TryRead(file.GetString()!) is not byte[] bytes) continue;
            try
            {
                using var doc=JsonDocument.Parse(bytes,new JsonDocumentOptions{AllowTrailingCommas=true,CommentHandling=JsonCommentHandling.Skip});
                if(!doc.RootElement.TryGetProperty("paths",out var clips)) continue;
                foreach(var clip in clips.EnumerateArray())
                {
                    if(!clip.TryGetProperty("transforms",out var frames)) continue;
                    var keys=frames.EnumerateArray().Select(f=>new CameraKey(ReadNumberProp(f,"timestamp",props,0),
                        [V(f,"eye"),V(f,"center",0,0,-1),V(f,"up",0,1,0)])).OrderBy(k=>k.Time).ToArray();
                    if(keys.Length>0) env.Clips.Add(new(Math.Max(.001,ReadNumberProp(clip,"duration",props,keys[^1].Time)),keys));
                }
            }
            catch(Exception ex) when(ex is JsonException or InvalidOperationException){Config.Log(ex);}
        }
        return env;
    }

    sealed record ModelShader(string Vertex,string Fragment,JsonElement Pass,Dictionary<string,string> Values,List<string?> Extra);
    static ModelShader? ReadShader(string material,SceneVfs vfs,Dictionary<string,JsonElement> props,Func<string,string?> texture)
    {
        if(vfs.TryRead(material) is not byte[] bytes) return null;
        try
        {
            using var doc=JsonDocument.Parse(bytes,new JsonDocumentOptions{AllowTrailingCommas=true,CommentHandling=JsonCommentHandling.Skip});
            if(!doc.RootElement.TryGetProperty("passes",out var passes)||passes.GetArrayLength()==0) return null;
            var pass=passes[0];
            var name=ReadRawStringProp(pass,"shader");
            if(string.IsNullOrEmpty(name)||vfs.TryRead("shaders/"+name+".vert") is not byte[] vert ||
                vfs.TryRead("shaders/"+name+".frag") is not byte[] frag) return null;
            var values=new Dictionary<string,string>();
            if(pass.TryGetProperty("usershadervalues",out var users)&&users.ValueKind==JsonValueKind.Object)
                foreach(var u in users.EnumerateObject())
                    if(u.Value.ValueKind==JsonValueKind.String && props.TryGetValue(u.Name,out var value))
                        values[u.Value.GetString()!]=value.ToString();
            var extra=new List<string?>();
            if(pass.TryGetProperty("textures",out var t)&&t.ValueKind==JsonValueKind.Array)
                foreach(var entry in t.EnumerateArray().Skip(1).Take(7))
                    extra.Add(entry.ValueKind==JsonValueKind.String ? texture(entry.GetString()!) : null);
            return new(Encoding.UTF8.GetString(vert),Encoding.UTF8.GetString(frag),pass.Clone(),values,extra);
        }
        catch(Exception ex) when(ex is JsonException or InvalidOperationException){Config.Log(ex);return null;}
    }
}
